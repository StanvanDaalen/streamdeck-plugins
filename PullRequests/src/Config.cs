using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StanPullRequests;

/// <summary>Something you still have to fill in or correct; the message is short enough for a dial.</summary>
internal sealed class ConfigException(string message) : Exception(message);

/// <summary>A repository to follow. Teams: which ones have to approve, "dev" and/or "test".</summary>
internal sealed record Repo(string Owner, string Name, string Label, IReadOnlyList<string> Teams)
{
    public string Full => Owner + "/" + Name;
}

internal sealed record Config(IReadOnlyList<Repo> Repos, string Org, string DevTeam, string TestTeam, bool Drafts, int Seconds, string Ticket, string ListUrl)
{
    public const int DefaultSeconds = 60, LeastSeconds = 30; // keep in step with pi.html
    private static readonly Regex Word = new(@"^[A-Za-z0-9._-]+$");

    /// <summary>The words that are kept in settings.json, as pi.html sends them.</summary>
    public static readonly string[] Keys = { "repos", "org", "devTeam", "testTeam", "drafts", "seconds", "ticket", "listUrl" };

    public static Config Of(JsonObject s)
    {
        string Str(string key) => s[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t.Trim() : "";
        string Slug(string key, string name) => Str(key) is var t && (t == "" || Word.IsMatch(t)) ? t : throw new ConfigException("Check the " + name);
        var repos = Parse(Str("repos"));
        int seconds = int.TryParse(Str("seconds"), out int n) ? Math.Clamp(n, LeastSeconds, 3600) : DefaultSeconds;
        return new(repos, Slug("org", "organization"), Slug("devTeam", "dev team"), Slug("testTeam", "test team"), Str("drafts") == "on", seconds, Str("ticket"), Str("listUrl"));
    }

    /// <summary>One repository on a line: owner/repo | LABEL | dev, test. Label and teams can be left out; without teams it is test.</summary>
    public static List<Repo> Parse(string text)
    {
        var list = new List<Repo>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "" || line[0] == '#') continue;
            var parts = line.Split('|').Select(p => p.Trim()).ToArray();
            var name = Regex.Replace(parts[0], @"^https://github\.com/", "").Trim('/').Split('/');
            if (name.Length != 2 || name.Any(p => !Word.IsMatch(p) || p is "." or "..")) throw new ConfigException("Check " + parts[0]);
            var teams = (parts.Length > 2 ? parts[2] : "").ToLowerInvariant().Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            if (teams.FirstOrDefault(t => t is not ("dev" or "test")) is { } unknown) throw new ConfigException("Unknown team " + unknown);
            if (teams.Count == 0) teams.Add("test");
            var label = parts.Length > 1 && parts[1] != "" ? parts[1] : ShortName(name[1]);
            if (!list.Any(r => r.Full.Equals(name[0] + "/" + name[1], StringComparison.OrdinalIgnoreCase))) list.Add(new(name[0], name[1], label, teams));
        }
        return list;
    }

    /// <summary>The capitals of the name when it has a few (WebShop: WS), otherwise the name itself.</summary>
    private static string ShortName(string repo)
    {
        var capitals = new string(repo.Where(char.IsAsciiLetterUpper).ToArray());
        return capitals.Length is > 1 and < 5 ? capitals : repo;
    }

    /// <summary>The page a click on the key opens: your own, that of the organization, or the list for exactly these repositories.</summary>
    public string List
    {
        get
        {
            if (Uri.TryCreate(ListUrl, UriKind.Absolute, out var own) && own.Scheme == Uri.UriSchemeHttps) return own.AbsoluteUri;
            var where = Org != "" ? "org:" + Org : string.Join(' ', Repos.Select(r => "repo:" + r.Full));
            return "https://github.com/pulls?q=" + Uri.EscapeDataString(("is:open is:pr " + where).Trim());
        }
    }
}
