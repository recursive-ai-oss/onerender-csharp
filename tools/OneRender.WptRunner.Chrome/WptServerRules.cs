using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OneRender.WptRunner.Chrome;

/// <summary>
/// The part of the suite's own server that CSS tests rely on: server-side substitution in files whose name has a <c>.sub</c> flag
/// (<c>{{host}}</c>, <c>{{hosts[alt][]}}</c>, <c>{{ports[http][0]}}</c>, <c>{{domains[www]}}</c>, <c>{{location[...]}}</c>, <c>{{uuid()}}</c>),
/// and the <c>?pipe=header(name,value)</c> / <c>status(code)</c> response pipes. Names here are loopback names rather than the
/// suite's reserved test domains, so no host resolver rules are needed: the primary host is <c>127.0.0.1</c> and the alternate
/// ("cross-origin") host is <c>localhost</c>, which a browser treats as a different origin and site.
/// </summary>
public static partial class WptServerRules
{
    /// <summary>The host tests are served from.</summary>
    public const string PrimaryHost = "127.0.0.1";

    /// <summary>The host of <c>hosts[alt]</c>: a different origin that reaches the same server.</summary>
    public const string AlternateHost = "localhost";

    /// <summary>True for a file whose name carries the <c>.sub</c> flag (<c>x.sub.html</c>, <c>x.sub.https.html</c>): WPT substitutes in it.</summary>
    public static bool IsSubstituted(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        return name.Contains(".sub.", StringComparison.Ordinal);
    }

    /// <summary>Replaces every <c>{{...}}</c> variable of a <c>.sub</c> file; an unknown variable is left as it is.</summary>
    /// <param name="text">The file text.</param>
    /// <param name="port">The server's port, which is also the value of every <c>ports[...]</c> entry.</param>
    /// <param name="path">The WPT-relative path of the file (for <c>location</c>).</param>
    public static string Substitute(string text, int port, string path)
    {
        string p = port.ToString(CultureInfo.InvariantCulture);
        return Variable().Replace(text, m =>
        {
            string v = m.Groups[1].Value.Trim();
            switch (v)
            {
                case "host":
                case "hosts[][]":
                    return PrimaryHost;
                case "hosts[alt][]":
                    return AlternateHost;
                case "uuid()":
                    return "00000000-0000-4000-8000-000000000000";
            }

            Match g = Index().Match(v);
            if (g.Success)
            {
                string kind = g.Groups[1].Value, a = g.Groups[2].Value, b = g.Groups[3].Value;
                switch (kind)
                {
                    case "hosts":
                        // An IP address has no subdomains, so every subdomain host is a name under the alternate host.
                        return b.Length > 0 ? b + "." + AlternateHost : a == "alt" ? AlternateHost : PrimaryHost;
                    case "domains":
                        return a == "" ? PrimaryHost : a + "." + AlternateHost;
                    case "ports":
                        return p;
                    case "location":
                        return a switch
                        {
                            "scheme" => "http",
                            "host" => PrimaryHost + ":" + p,
                            "hostname" => PrimaryHost,
                            "port" => p,
                            "server" => "http://" + PrimaryHost + ":" + p,
                            "path" => "/" + path,
                            _ => m.Value,
                        };
                }
            }

            return m.Value;
        });
    }

    /// <summary>Reads <c>?pipe=a(x,y)|b(z)</c>: the headers to add and the status to answer with (200 when none).</summary>
    public static (List<(string Name, string Value)> Headers, int Status) ParsePipe(string? query, int port)
    {
        var headers = new List<(string, string)>();
        int status = 200;
        if (query is null)
        {
            return (headers, status);
        }

        foreach (string part in query.TrimStart('?').Split('&'))
        {
            if (!part.StartsWith("pipe=", StringComparison.Ordinal))
            {
                continue;
            }

            string pipes = Uri.UnescapeDataString(part[5..]);
            // Substitution applies inside pipe arguments too (an allowed origin names the primary host and port).
            pipes = Substitute(pipes, port, "");
            foreach (Match m in Pipe().Matches(pipes))
            {
                string name = m.Groups[1].Value, args = m.Groups[2].Value;
                if (name == "header")
                {
                    int comma = args.IndexOf(',', StringComparison.Ordinal);
                    if (comma > 0)
                    {
                        headers.Add((args[..comma].Trim(), args[(comma + 1)..].Trim()));
                    }
                }
                else if (name == "status" && int.TryParse(args, NumberStyles.None, CultureInfo.InvariantCulture, out int s))
                {
                    status = s;
                }
            }
        }

        return (headers, status);
    }

    /// <summary>Reads a <c>.headers</c> file: one <c>Name: value</c> per line; blank lines and lines without a colon are ignored.</summary>
    public static List<(string Name, string Value)> ParseHeadersFile(string text)
    {
        var headers = new List<(string, string)>();
        foreach (string line in text.Split('\n'))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.Add((line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        return headers;
    }

    [GeneratedRegex(@"\{\{([^{}]*)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();

    [GeneratedRegex(@"^(hosts|domains|ports|location)\[([^\]]*)\](?:\[([^\]]*)\])?$", RegexOptions.CultureInvariant)]
    private static partial Regex Index();

    [GeneratedRegex(@"(?:^|\|)([a-z_]+)\(([^|]*?)\)(?=\||$)", RegexOptions.CultureInvariant)]
    private static partial Regex Pipe();
}
