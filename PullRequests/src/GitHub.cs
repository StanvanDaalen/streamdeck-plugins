using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StanPullRequests;

internal enum Review { Waiting, Approved, Rejected }

/// <summary>An open pull request. Test and Dev are null when that team does not count here; Overall is used when the teams are not known.</summary>
internal sealed record Pull(string Repo, string Label, int Number, string Title, string Url, string? Ticket, string Rest, bool Teams, Review? Test, Review? Dev, Review Overall)
{
    public string Key => Repo + "#" + Number;
}

internal sealed record Group(string Label, IReadOnlyList<Pull> Pulls);

/// <summary>GitHub said no or could not be reached. Offline: what was there before is still worth showing.</summary>
internal sealed class GitHubException(string message, bool offline = false, int status = 0) : Exception(message)
{
    public bool Offline => offline;
    public int Status => status;
}

/// <summary>Reads from GitHub, with one token. It only ever asks (GET). An answer that did not change does not count for GitHub's limit.</summary>
internal sealed class GitHub(string? token) : IDisposable
{
    /// <summary>Another address only while testing: a token never goes anywhere else.</summary>
    private static readonly string Api = Store.Testing && Environment.GetEnvironmentVariable("STAN_PULLREQUESTS_API") is { Length: > 0 } a ? a : "https://api.github.com";
    private static readonly TimeSpan TeamsKept = TimeSpan.FromHours(1);

    private sealed record Page(string ETag, JsonArray Body, string? Next);
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _few = new(6, 6);
    private Dictionary<string, Page> _pages = new(), _used = new();
    private readonly Dictionary<string, (DateTime At, HashSet<string>? Members)> _teams = new();

    public void Dispose() => _http.Dispose();

    public async Task<List<Group>> ReadAsync(Config c)
    {
        _used = new();
        var groups = await Task.WhenAll(c.Repos.Select(async repo =>
        {
            var org = c.Org != "" ? c.Org : repo.Owner;
            // Both teams or none: half a verdict would look like a whole one.
            var teams = new Dictionary<string, HashSet<string>>();
            foreach (var t in repo.Teams)
                if (await MembersAsync(org, t == "dev" ? c.DevTeam : c.TestTeam) is { } members) teams[t] = members;
            var known = teams.Count == repo.Teams.Count ? teams : null;
            var all = (await AllAsync($"/repos/{repo.Full}/pulls?state=open")).OfType<JsonObject>().ToList();
            var open = all.Where(p => c.Drafts || (bool?)p["draft"] != true);
            var ticket = c.Ticket != "" ? c.Ticket : Verdict.Prefix(all.Select(p => (string?)p["title"] ?? ""));
            var pulls = await Task.WhenAll(open.Select(async p => Verdict.Of(repo, p, await AllAsync($"/repos/{repo.Full}/pulls/{(int)p["number"]!}/reviews"), known, ticket)));
            return new Group(repo.Label, pulls.OrderByDescending(p => p.Number).ToList());
        }));
        lock (_pages) _pages = _used; // forgets the pages of what is closed
        return groups.ToList();
    }

    /// <summary>Who is in a team, or null when there is no such team or the token may not see it.</summary>
    private async Task<HashSet<string>?> MembersAsync(string org, string slug)
    {
        if (slug == "") return null;
        var key = (org + "/" + slug).ToLowerInvariant();
        lock (_teams) if (_teams.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < (hit.Members == null ? TimeSpan.FromMinutes(5) : TeamsKept)) return hit.Members;
        HashSet<string>? members = null;
        try { members = (await AllAsync($"/orgs/{org}/teams/{slug}/members")).Select(u => ((string?)u?["login"] ?? "").ToLowerInvariant()).ToHashSet(); }
        catch (GitHubException e) when (e.Status is 403 or 404) { Log.Write("the token may not read the team, so all reviews count together"); }
        lock (_teams) _teams[key] = (DateTime.UtcNow, members);
        return members;
    }

    private async Task<List<JsonNode?>> AllAsync(string path)
    {
        var items = new List<JsonNode?>();
        string? url = Api + path + (path.Contains('?') ? '&' : '?') + "per_page=100";
        for (int n = 0; url != null && n < 20; n++)
        {
            var page = await PageAsync(url, path);
            lock (page.Body) items.AddRange(page.Body);
            url = page.Next;
        }
        return items;
    }

    private async Task<Page> PageAsync(string url, string path)
    {
        Page? old;
        lock (_pages) old = _pages.GetValueOrDefault(url);
        await _few.WaitAsync();
        try
        {
            var at = url;
            for (int hop = 0; ; hop++)
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, at);
                ask.Headers.Accept.ParseAdd("application/vnd.github+json");
                ask.Headers.UserAgent.ParseAdd("streamdeck-pull-requests");
                ask.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                if (token != null) ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (old != null) ask.Headers.TryAddWithoutValidation("If-None-Match", old.ETag);
                using var answer = await _http.SendAsync(ask);
                // A repository with a new name: GitHub sends you on.
                if ((int)answer.StatusCode is 301 or 302 or 307 or 308 && hop < 3 && answer.Headers.Location is { } to && Ours(new Uri(new Uri(at), to).AbsoluteUri) is { } next) { at = next; continue; }
                if (answer.StatusCode == HttpStatusCode.NotModified && old != null) return Keep(url, old);
                if (!answer.IsSuccessStatusCode) throw Error(answer, path);
                var body = JsonNode.Parse(await answer.Content.ReadAsStringAsync()) as JsonArray ?? throw new GitHubException("GitHub error");
                return Keep(url, new(answer.Headers.ETag?.ToString() ?? "", body, Next(answer)));
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { Log.Write("no answer: " + e.GetType().Name + ", " + e.Message); throw new GitHubException("No connection", true); }
        catch (System.Text.Json.JsonException) { throw new GitHubException("GitHub error", true); }
        finally { _few.Release(); }
    }

    private Page Keep(string url, Page page)
    {
        if (page.ETag != "") lock (_pages) _used[url] = page;
        return page;
    }

    private static string? Ours(string url) => url.StartsWith(Api + "/", StringComparison.OrdinalIgnoreCase) ? url : null;

    private static string? Next(HttpResponseMessage answer)
    {
        if (!answer.Headers.TryGetValues("Link", out var links)) return null;
        var m = Regex.Match(string.Join(",", links), "<([^>]+)>;\\s*rel=\"next\"");
        return m.Success ? Ours(m.Groups[1].Value) : null;
    }

    private static GitHubException Error(HttpResponseMessage answer, string path)
    {
        int status = (int)answer.StatusCode;
        bool limit = status == 429 || status == 403 && (answer.Headers.RetryAfter != null || answer.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0");
        if (status == 401) return new("Token not valid", false, status);
        if (limit) return new("GitHub limit reached", true, 429);
        var parts = path.Split('/', '?');
        if (status is 403 or 404) return new("No access to " + (parts.Length > 3 ? parts[3] : "GitHub"), false, status);
        return new("GitHub error " + status, status >= 500, status);
    }
}

/// <summary>What the reviews of a pull request add up to.</summary>
internal static class Verdict
{
    public static Pull Of(Repo repo, JsonObject p, IEnumerable<JsonNode?> reviews, IReadOnlyDictionary<string, HashSet<string>>? teams, string ticket)
    {
        // The last decision of each person counts. A comment takes nothing back; a dismissed review does.
        var last = new Dictionary<string, string>();
        foreach (var r in reviews)
            if (((string?)r?["user"]?["login"])?.ToLowerInvariant() is { Length: > 0 } who && (string?)r!["state"] is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")
                last[who] = (string)r!["state"]!;

        Review Among(Func<string, bool> counts)
        {
            var said = last.Where(x => counts(x.Key)).Select(x => x.Value).ToList();
            return said.Contains("CHANGES_REQUESTED") ? Review.Rejected : said.Contains("APPROVED") ? Review.Approved : Review.Waiting;
        }
        Review? Team(string t) => teams != null && repo.Teams.Contains(t) ? Among(teams[t].Contains) : null;

        int number = (int)p["number"]!;
        var title = (string?)p["title"] ?? "";
        var url = (string?)p["html_url"] ?? "";
        if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) url = $"https://github.com/{repo.Full}/pull/{number}";
        return new(repo.Full, repo.Label, number, title, url, Ticket(ticket, title, (string?)p["head"]?["ref"], (string?)p["body"]), Rest(ticket, title), teams != null, Team("test"), Team("dev"), Among(_ => true));
    }

    /// <summary>With the prefix ABC: ABC-123 in the title, else in the name of the branch, else in the description. Also "abc 123", "Abc_123" and "ABC - 123": always comes back as ABC-123.</summary>
    public static string? Ticket(string prefix, params string?[] texts)
    {
        if (Pattern(prefix) is not { } pattern) return null;
        foreach (var t in texts)
            if (t != null && Regex.Match(t, "(?<![A-Za-z0-9])" + pattern, Loose) is { Success: true } m)
                return Bare(prefix).ToUpperInvariant() + "-" + m.Groups[1].Value;
        return null;
    }

    /// <summary>Nothing filled in: the letters most titles start with, written like ABC-123. Then "abc 123" is found as well.</summary>
    public static string Prefix(IEnumerable<string> titles) =>
        titles.Select(t => Regex.Match(t, @"^[\s\[(]*([A-Z][A-Z0-9]{1,9})-[0-9]+(?![0-9A-Za-z])")).Where(m => m.Success).GroupBy(m => m.Groups[1].Value)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key ?? "";

    /// <summary>The title without the ticket it starts with.</summary>
    public static string Rest(string prefix, string title) =>
        Pattern(prefix) is { } pattern && Regex.Replace(title, @"^[\s\[(]*" + pattern + @"[\s\])\-\u2013\u2014_:.|/]*", "", Loose) is { Length: > 0 } rest ? rest : title;

    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    /// <summary>Someone may fill in "ABC-".</summary>
    private static string Bare(string prefix) => prefix.Trim().TrimEnd('-', '_', ' ', '#', ':');
    private static string? Pattern(string prefix) => Bare(prefix) is { Length: > 0 } p ? Regex.Escape(p) + @"[-\u2013\u2014_ :#./]{0,3}([0-9]+)(?![0-9])" : null;
}
