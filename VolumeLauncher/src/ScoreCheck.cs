using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// "Check score" in the settings: tests every step between a match on screen and its score on the dial, so someone
/// for whom the score does not show can see (and copy for whoever helps) where it stops: the settings, what the
/// service reports, the clubs found in it, the connection to ESPN (refused, blocked, a proxy or a virus scanner in
/// between) and whether ESPN lists the match. Only ESPN's public scoreboard is asked; nothing about you is sent.
/// </summary>
public static class ScoreCheck
{
    private const string Path_ = "/apis/site/v2/sports/soccer/all/scoreboard?limit=500";
    private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    private static readonly object SeenLock = new();
    private static (DateTime At, string Service, string Title, string Artist, (string Home, string Away)? Match, string? Score)? _seen;

    /// <summary>What the dial last read from a streaming service, for the check (called on every refresh; cheap).</summary>
    public static void Saw(string service, string title, string artist, (string Home, string Away)? match, string? score)
    {
        lock (SeenLock)
        {
            // Another dial playing music meanwhile does not replace a match seen in the last 30 seconds.
            if (match == null && _seen is { Match: not null } last && DateTime.Now - last.At < TimeSpan.FromSeconds(30)) return;
            _seen = (DateTime.Now, service, title, artist, match, score);
        }
    }

    public sealed record Line(bool? Ok, string Label, string Detail);

    public static async Task<List<Line>> RunAsync()
    {
        var lines = new List<Line>();
        var g = SettingsStore.Current;
        lines.Add(new(g.ShowScore, "Score setting", g.ShowScore ? "on" : "off: turn on Score under Streaming → Football"));
        lines.Add(new(g.EpisodeArt, "Look up pictures online", g.EpisodeArt ? "on" : "off: football (badges and score) needs it on"));

        (DateTime At, string Service, string Title, string Artist, (string Home, string Away)? Match, string? Score)? seen;
        lock (SeenLock) seen = _seen;
        if (seen is { } s)
        {
            var ago = DateTime.Now - s.At;
            lines.Add(new(null, "Last seen", $"{s.Service}, {(ago.TotalMinutes < 1 ? "just now" : $"{(int)ago.TotalMinutes} min ago")}: \"{s.Title}\"{(s.Artist.Length > 0 ? $" / \"{s.Artist}\"" : "")}"));
            lines.Add(s.Match is { } m
                ? new(true, "Clubs found", $"{m.Home} v {m.Away}")
                : new(false, "Clubs found", "none: the title names no match the plugin recognises"));
            if (s.Match != null)
                lines.Add(new(s.Score != null, "Score on dial", s.Score ?? "none yet"));
        }
        else lines.Add(new(null, "Last seen", "no streaming service since the plugin started: start the match, then check again"));

        // The connection to ESPN, the way the plugin asks it, then like a browser and on ESPN's second address.
        var (status, detail, issuer, proxy) = await Ask("site.api.espn.com", "StreamDeck-VolumeLauncher/3.11");
        lines.Add(new(status == 200, "ESPN", detail));
        if (proxy != null) lines.Add(new(null, "Proxy", proxy + " (a VPN, virus scanner or company network sits in between)"));
        if (issuer != null) lines.Add(Scanner(issuer)
            ? new(false, "Certificate", issuer + " (a virus scanner or proxy reads the connection; try ESPN with its web protection off)")
            : new(null, "Certificate", issuer));
        if (status != 200)
        {
            var (b, bDetail, _, _) = await Ask("site.api.espn.com", BrowserAgent);
            lines.Add(new(b == 200, "ESPN as browser", bDetail + (b == 200 ? " (ESPN only refuses the plugin's name)" : "")));
            var (w, wDetail, _, _) = await Ask("site.web.api.espn.com", "StreamDeck-VolumeLauncher/3.11");
            lines.Add(new(w == 200, "ESPN second address", wDetail));
            if (w == 200)
            {
                Espn.UseSecond();
                Matches.RetryNow();
            }
            if (w == 200)
                lines.Add(new(null, "Meaning", $"ESPN blocks its first address for this connection; the plugin now uses the second one, so the score shows within a minute."));
            else if (status == 403 && b != 200)
                lines.Add(new(null, "Meaning", "ESPN refuses this internet connection. Open the ESPN link in Chrome on this PC: \"Access Denied\" there too means ESPN blocks this address (often a VPN, or a while after many requests). Restarting the router or turning off a VPN usually helps."));
        }

        lines.Add(new(null, "Scoreboard", Matches.BoardState(seen?.Match)));
        return lines;
    }

    /// <summary>Asks ESPN's scoreboard once: the status with what came back, the certificate's issuer and any proxy.</summary>
    private static async Task<(int Status, string Detail, string? Issuer, string? Proxy)> Ask(string host, string agent)
    {
        var uri = new Uri("https://" + host + Path_);
        string? issuer = null;
        string? proxy = null;
        try
        {
            var p = HttpClient.DefaultProxy.GetProxy(uri);
            if (p != null && p != uri) proxy = p.Host + ":" + p.Port;
        }
        catch { }
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                // The issuer's organisation and name ("Let's Encrypt, YR1"); a virus scanner puts its own here.
                if (cert?.Issuer is { } i)
                {
                    var o = Regex.Match(i, @"O=""?([^,""]+)");
                    var cn = Regex.Match(i, @"CN=([^,]+)");
                    issuer = string.Join(", ", new[] { o.Success ? o.Groups[1].Value : null, cn.Success ? cn.Groups[1].Value : null }.OfType<string>().Distinct());
                    if (issuer.Length == 0) issuer = i;
                }
                return errors == SslPolicyErrors.None;
            },
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(agent);
        var watch = Stopwatch.StartNew();
        try
        {
            using var r = await http.GetAsync(uri);
            var body = await r.Content.ReadAsStringAsync();
            int code = (int)r.StatusCode;
            var server = r.Headers.Server.ToString();
            string detail;
            if (r.IsSuccessStatusCode)
            {
                int games = Regex.Matches(body, "\"competitions\"").Count;
                detail = $"{code} OK, {games} matches today ({watch.ElapsedMilliseconds} ms)";
            }
            else
            {
                // Akamai's refusal names a reference to quote to ESPN; any other text, its first words.
                var text = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(body, "<[^>]+>", " ")), @"\s+", " ").Trim();
                text = Regex.Replace(text, @"^(Access Denied )+", "Access Denied ");
                if (text.Length > 140) text = text[..140] + "…";
                detail = $"{code} {r.ReasonPhrase}{(server.Length > 0 ? $" from {server}" : "")}{(text.Length > 0 ? $": {text}" : "")}";
            }
            return (code, detail, issuer, proxy);
        }
        catch (Exception e)
        {
            var inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            var why = e is TaskCanceledException ? "no answer within 10 s" : inner.Message;
            if (issuer != null) why += $" (certificate from {issuer})";
            return (0, "no connection: " + why, issuer, proxy);
        }
    }

    // Virus scanners and proxies that read HTTPS put their own name in the certificate.
    private static bool Scanner(string issuer) =>
        Regex.IsMatch(issuer, "F-Secure|WithSecure|Ziggo|Avast|AVG|Kaspersky|ESET|Bitdefender|Norton|Gen Digital|McAfee|Sophos|Trend Micro|Fortinet|FortiGate|Zscaler|Netskope|Cisco Umbrella|Palo Alto|Untangle|Malwarebytes|Avira|Panda|Webroot|NordVPN|Surfshark|ProtonVPN|Fiddler|Charles|mitmproxy", RegexOptions.IgnoreCase);

    /// <summary>The plugin's version, from its manifest next to the bin folder.</summary>
    public static string Version()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "..", "manifest.json");
            if (!File.Exists(file)) return typeof(ScoreCheck).Assembly.GetName().Version?.ToString() ?? "?";
            var text = File.ReadAllText(file);
            return Regex.Match(text, @"""Version""\s*:\s*""([^""]+)""").Groups[1].Value;
        }
        catch { return "?"; }
    }

    /// <summary>The report as plain text, to paste in a message.</summary>
    public static string Text(List<Line> lines, string version) =>
        $"Volume & Launcher {version} score check, {DateTime.Now:yyyy-MM-dd HH:mm}\n" +
        string.Join("\n", lines.Select(l => $"{(l.Ok switch { true => "OK  ", false => "FAIL", null => "    " })} {l.Label}: {l.Detail}"));
}
