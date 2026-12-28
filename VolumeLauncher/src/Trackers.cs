using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Trakt, Simkl and TVmaze: an episode or film you finish in the browser is marked as watched there, and the next
/// episodes of your Trakt and Simkl lists come into Continue Watching. Logging in happens on their own site; the
/// tokens are kept encrypted for your Windows account in %APPDATA%\StanGameVolume\trackers.dat. IMDb lets no app write.
/// </summary>
internal static class Trackers
{
    private const string Agent = "StreamDeck-VolumeLauncher/3.29", Query = "app-name=streamdeck-volume-launcher&app-version=3.29";
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";

    public sealed class Account
    {
        /// <summary>Trakt and Simkl: the id of your own (free) app there.</summary>
        public string ClientId { get; set; } = "";
        public string Access { get; set; } = "";
        public string Refresh { get; set; } = "";
        public DateTime Expires { get; set; } = DateTime.MaxValue;
        /// <summary>TVmaze: the user name that goes with the key in <see cref="Access"/>.</summary>
        public string User { get; set; } = "";
    }

    /// <summary>Finished, but not yet passed on (no connection): tried again later.</summary>
    public sealed class Waiting { public string Tracker { get; set; } = ""; public Watched Item { get; set; } = new(); public bool Undo { get; set; } }

    private sealed class Saved { public Dictionary<string, Account> Accounts { get; set; } = new(); public List<Waiting> Queue { get; set; } = new(); }

    private static readonly string[] Ids = { "trakt", "simkl", "tvmaze" };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly SemaphoreSlim OneByOne = new(1, 1); // also keeps to their limit of one write a second
    private static readonly object Lock = new();
    private static readonly Dictionary<string, (string Text, string Code)> Doing = new();
    private static readonly Dictionary<string, CancellationTokenSource> Logins = new();
    private static readonly Dictionary<string, List<Watched>> Next = new();
    private static readonly Dictionary<string, string> Stamp = new();
    private static readonly SemaphoreSlim Wake = new(0, 1);
    private static Saved _saved = new();
    private static string FilePath => Path.Combine(SettingsStore.Dir, "trackers.dat");

    /// <summary>A login went a step further, or a list came in.</summary>
    public static event Action? Changed;

    // A test runs against its own server instead of the real ones.
    private static readonly string? Test = SettingsStore.Testing ? Environment.GetEnvironmentVariable("GAMEVOLUME_TRACKERS") : null;
    private static string Url(string host, string path) => Test is { } t ? $"{t}/{host}/{path}" : $"https://{host}/{path}";

    private static bool Connected(string id) { lock (Lock) return _saved.Accounts.TryGetValue(id, out var a) && a.Access.Length > 0; }
    public static bool Any => Ids.Any(Connected);

    public static void Start()
    {
        try
        {
            if (File.Exists(FilePath))
                _saved = JsonSerializer.Deserialize<Saved>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser)) ?? new();
        }
        catch (Exception e) { SettingsStore.Log("trackers load: " + e.Message); }
        _ = Task.Run(Loop);
    }

    private static void Save()
    {
        lock (Lock)
        {
            try
            {
                var tmp = FilePath + ".tmp";
                File.WriteAllBytes(tmp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_saved), null, DataProtectionScope.CurrentUser));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception e) { SettingsStore.Log("trackers save: " + e.Message); }
        }
    }

    private static void Tell(string id, string text, string code = "") { lock (Lock) Doing[id] = (text, code); Changed?.Invoke(); }

    /// <summary>For the settings page: never the tokens.</summary>
    public static JsonObject State()
    {
        var all = new JsonObject();
        lock (Lock)
            foreach (var id in Ids)
            {
                var a = _saved.Accounts.GetValueOrDefault(id);
                var (text, code) = Doing.GetValueOrDefault(id, ("", ""));
                all[id] = new JsonObject { ["on"] = a is { Access.Length: > 0 }, ["clientId"] = a?.ClientId ?? "", ["text"] = text, ["code"] = code,
                    ["waiting"] = _saved.Queue.Count(q => q.Tracker == id) };
            }
        return all;
    }

    // ---------- logging in ----------

    /// <param name="with">The client id (Trakt, Simkl) or your email address there (TVmaze; not kept).</param>
    public static void Login(string id, string with)
    {
        if (!Ids.Contains(id) || with.Trim() is not { Length: > 0 } value) return;
        var stop = new CancellationTokenSource();
        lock (Lock) { if (Logins.TryGetValue(id, out var old)) old.Cancel(); Logins[id] = stop; }
        _ = Task.Run(async () =>
        {
            try
            {
                Tell(id, "Opening the login page…");
                var account = id == "tvmaze" ? await LoginMaze(value, stop.Token) : await LoginDevice(id, value, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                lock (Lock) { _saved.Accounts[id] = account; Stamp.Remove(id); if (id == "trakt") _calendarAt = default; }
                Save();
                Tell(id, "");
                try { Wake.Release(); } catch (SemaphoreFullException) { }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (InvalidOperationException e) { Tell(id, e.Message); }
            catch (Exception e) { SettingsStore.Log($"{id} login: {e.Message}"); Tell(id, "No connection"); }
        });
    }

    public static void Logout(string id)
    {
        lock (Lock)
        {
            if (Logins.Remove(id, out var login)) login.Cancel();
            if (_saved.Accounts.TryGetValue(id, out var a)) _saved.Accounts[id] = new Account { ClientId = a.ClientId };
            _saved.Queue.RemoveAll(q => q.Tracker == id);
            Next.Remove(id);
            if (id == "trakt") (_calendar, _calendarAt) = (new(), default);
        }
        Save();
        Tell(id, "");
    }

    private static async Task<Account> LoginDevice(string id, string clientId, CancellationToken stop)
    {
        bool trakt = id == "trakt";
        HttpContent Body(params (string Key, string Value)[] pairs) => trakt
            ? Json(new JsonObject(pairs.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))))
            : new FormUrlEncodedContent(pairs.Select(p => KeyValuePair.Create(p.Key, p.Value)));
        var host = trakt ? "auth.trakt.tv" : "api.simkl.com";
        var (status, r) = await Send(HttpMethod.Post, Url(host, trakt ? "oauth/device/code" : "oauth2/device"),
            trakt ? Body(("client_id", clientId)) : Body(("client_id", clientId), ("scope", "media:read media:write")));
        if (status != HttpStatusCode.OK || (string?)r?["device_code"] is not { } device || (string?)r["user_code"] is not { } code)
            throw new InvalidOperationException((int)status >= 500 ? "No connection" : "Client ID not accepted");
        var page = (string?)r["verification_uri_complete"] ?? (string?)r["verification_url"] ?? (string?)r["verification_uri"] ?? "";
        Tell(id, "Allow it on the page that opened. Code:", code);
        OpenPage(page, id);
        var until = DateTime.UtcNow.AddSeconds((double?)r["expires_in"] ?? 600);
        double wait = (double?)r["interval"] ?? 5;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(wait), stop);
            var (s, t) = await Send(HttpMethod.Post, Url(host, trakt ? "oauth/device/token" : "oauth2/token"), trakt
                ? Body(("code", device), ("client_id", clientId))
                : Body(("grant_type", DeviceGrant), ("client_id", clientId), ("device_code", device)));
            if (s == HttpStatusCode.OK && Tokens(new Account { ClientId = clientId }, t) is { } account)
            {
                // Simkl gives a login without the right to write rather than an error.
                if (!trakt && (string?)t?["scope"] is { Length: > 0 } scope && !scope.Contains("media:write")) throw new InvalidOperationException("Not allowed to mark as watched");
                return account;
            }
            var error = (string?)(t?["error"] as JsonValue) ?? "";
            if (s == HttpStatusCode.TooManyRequests || error == "slow_down") wait += 5;
            else if ((int)s is 404 or 410 || error == "expired_token") break;
            else if ((int)s is 409 or 418 || error == "access_denied") throw new InvalidOperationException("Not allowed on the page");
            else if (error == "invalid_client") throw new InvalidOperationException("Client ID not accepted");
        }
        throw new InvalidOperationException("The code expired. Connect again.");
    }

    private static async Task<Account> LoginMaze(string email, CancellationToken stop)
    {
        var (status, r) = await Send(HttpMethod.Post, Url("api.tvmaze.com", "v1/auth/start"), Json(new JsonObject { ["email"] = email, ["email_confirmation"] = false }));
        if (status != HttpStatusCode.OK || (string?)r?["token"] is not { } token)
            throw new InvalidOperationException((int)status switch { 404 => "No account with that email address", 401 => "Confirm your email address at TVmaze first", _ => "No connection" });
        Tell("tvmaze", "Allow it on the page that opened.");
        OpenPage((string?)r["confirm_url"] ?? "", "tvmaze");
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(Test == null ? 11 : 1), stop); // asked for: at most once in 10 seconds
            var (s, t) = await Send(HttpMethod.Post, Url("api.tvmaze.com", "v1/auth/poll"), Json(new JsonObject { ["token"] = token }));
            if (s == HttpStatusCode.OK && (string?)t?["apikey"] is { } key) return new Account { User = (string?)t["username"] ?? "", Access = key };
            if (s == HttpStatusCode.NotFound) break;
        }
        throw new InvalidOperationException("Not allowed in time. Connect again.");
    }

    // Only the tracker's own site: the address comes from its answer.
    private static void OpenPage(string url, string id)
    {
        if (Test != null) return;
        var site = id switch { "trakt" => "trakt.tv", "simkl" => "simkl.com", _ => "tvmaze.com" };
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && (u.Host == site || u.Host.EndsWith("." + site, StringComparison.Ordinal)))
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
    }

    private static Account? Tokens(Account a, JsonNode? t)
    {
        if ((string?)t?["access_token"] is not { Length: > 0 } access) return null;
        a.Access = access;
        a.Refresh = (string?)t["refresh_token"] ?? a.Refresh;
        a.Expires = DateTime.UtcNow.AddSeconds((double?)t["expires_in"] ?? 604800);
        return a;
    }

    // ---------- asking and telling ----------

    private static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static async Task<(HttpStatusCode, JsonNode?)> Send(HttpMethod method, string url, HttpContent? body = null, Action<HttpRequestMessage>? with = null)
    {
        using var m = new HttpRequestMessage(method, url) { Content = body };
        m.Headers.UserAgent.ParseAdd(Agent);
        with?.Invoke(m);
        using var r = await Http.SendAsync(m);
        var text = await r.Content.ReadAsStringAsync();
        try { return (r.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null); } catch (JsonException) { return (r.StatusCode, null); }
    }

    private sealed class LoggedOut : Exception;

    /// <summary>With your login, renewed when it runs out.</summary>
    private static async Task<(HttpStatusCode Status, JsonNode? Answer)> Call(string id, HttpMethod method, string path, JsonNode? body = null)
    {
        Account a;
        lock (Lock) a = _saved.Accounts.GetValueOrDefault(id) ?? new Account();
        if (a.Access.Length == 0) throw new LoggedOut();
        if (id != "tvmaze" && a.Expires < DateTime.UtcNow.AddDays(1)) await Renew(id, a);
        for (int turn = 0; ; turn++)
        {
            var url = id switch
            {
                "trakt" => Url("api.trakt.tv", path),
                "simkl" => Url("api.simkl.com", path + (path.Contains('?') ? "&" : "?") + Query + "&client_id=" + Uri.EscapeDataString(a.ClientId)),
                _ => Url("api.tvmaze.com", "v1/" + path),
            };
            var r = await Send(method, url, body == null ? null : Json(body), m =>
            {
                if (id == "tvmaze") m.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(a.User + ":" + a.Access)));
                else m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", a.Access);
                if (id == "trakt") { m.Headers.Add("trakt-api-version", "2"); m.Headers.TryAddWithoutValidation("trakt-api-key", a.ClientId); }
            });
            if (r.Item1 != HttpStatusCode.Unauthorized) return r;
            if (turn > 0 || id == "tvmaze") { Expired(id, a); throw new LoggedOut(); }
            await Renew(id, a);
        }
    }

    private static async Task Renew(string id, Account a)
    {
        var (s, t) = id == "trakt"
            ? await Send(HttpMethod.Post, Url("auth.trakt.tv", "oauth/token"), Json(new JsonObject { ["client_id"] = a.ClientId, ["refresh_token"] = a.Refresh, ["grant_type"] = "refresh_token", ["redirect_uri"] = "urn:ietf:wg:oauth:2.0:oob" }))
            : await Send(HttpMethod.Post, Url("api.simkl.com", "oauth2/token"), new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["client_id"] = a.ClientId, ["refresh_token"] = a.Refresh }));
        if (s == HttpStatusCode.OK && Tokens(a, t) != null) { Save(); return; } // Trakt's refresh token works only once
        if ((int)s is 400 or 401) { Expired(id, a); throw new LoggedOut(); }
        throw new HttpRequestException($"renew: {(int)s}");
    }

    private static void Expired(string id, Account a)
    {
        lock (Lock) (a.Access, a.Refresh) = ("", "");
        Save();
        SettingsStore.Log(id + ": login expired");
        Tell(id, "Login expired. Connect again.");
    }

    // ---------- finished watching ----------

    /// <summary>How far you are, from WatchHistory. Marks it once, when you really watched it to near the end.</summary>
    public static void Progress(Watched w, TimeSpan played)
    {
        if (w.Marked || w.MarkedAt != default || !Any || w.Info is not { VideoSite: false }) return;
        bool enough = w.Duration > 1
            ? w.Position / w.Duration >= .85 && played.TotalSeconds >= Math.Min(600, w.Duration * .25) // not when you only jumped to the end
            // Disney+ does not tell: by the time it played. TVmaze counts the broadcast with its commercials, hence the 70%.
            : w.Series.Length > 0 && EpisodeArt.Minutes(w.Series, w.Season, w.Episode, w.Title) is { } min && played.TotalMinutes >= min * .7;
        if (!enough) return;
        (w.Marked, w.MarkedAt) = (true, w.At);
        Watched(w, true);
    }

    /// <summary>Marks it as watched at your trackers, or takes that back.</summary>
    public static void Watched(Watched w, bool on)
    {
        lock (Lock)
            foreach (var id in Ids.Where(Connected))
            {
                if (w.Series.Length == 0 && id == "tvmaze") continue; // TVmaze has no films
                // Not told yet: then there is nothing to take back.
                if (!on && _saved.Queue.RemoveAll(q => q.Tracker == id && !q.Undo && q.Item.Url == w.Url && q.Item.MarkedAt == w.MarkedAt) > 0) continue;
                _saved.Queue.Add(new Waiting { Tracker = id, Item = w.Copy(), Undo = !on });
            }
        Save();
        try { Wake.Release(); } catch (SemaphoreFullException) { }
    }

    /// <summary>Takes back what <see cref="Mark"/> did: at Trakt only that one time, so when you saw it before stays.</summary>
    private static async Task<bool> Unmark(string id, Watched w)
    {
        if (id != "trakt")
        {
            if (w.Series.Length == 0 || await EpisodeArt.Lookup(w.Series, w.Season, w.Episode, w.Title) is not { } e) return true;
            if (id == "tvmaze") return true; // no way to do that there
            var ids = new JsonObject { ["tvdb"] = e.Tvdb };
            if (e.Imdb.Length > 0) ids["imdb"] = e.Imdb;
            return Done(id, w, await Call(id, HttpMethod.Post, "sync/history/remove", new JsonObject { ["shows"] = new JsonArray(new JsonObject { ["title"] = e.Name, ["ids"] = ids,
                ["seasons"] = new JsonArray(new JsonObject { ["number"] = e.Season, ["episodes"] = new JsonArray(new JsonObject { ["number"] = e.Number }) }) }) }));
        }
        string At(double minutes) => Uri.EscapeDataString(w.MarkedAt.AddMinutes(minutes).ToString("yyyy-MM-ddTHH:mm:ss.000Z"));
        var (s, found) = await Call(id, HttpMethod.Get, $"sync/history/{(w.Series.Length > 0 ? "episodes" : "movies")}?limit=50&start_at={At(-1)}&end_at={At(1)}");
        if (s != HttpStatusCode.OK) return (int)s is >= 400 and < 429;
        var mine = (found as JsonArray ?? []).Where(x => DateTime.TryParse((string?)x?["watched_at"], null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            && Math.Abs((at - w.MarkedAt).TotalSeconds) < 2).Select(x => (long?)x!["id"]).OfType<long>().ToList();
        if (mine.Count == 0) return true;
        return Done(id, w, await Call(id, HttpMethod.Post, "sync/history/remove", new JsonObject { ["ids"] = new JsonArray(mine.Select(x => (JsonNode)x).ToArray()) }));
    }

    /// <summary>True when it is done with, also when they do not know it; false to try again later.</summary>
    private static async Task<bool> Mark(string id, Watched w)
    {
        var at = w.MarkedAt != default ? w.MarkedAt : w.At;
        if (w.Series.Length > 0)
        {
            if (await EpisodeArt.Lookup(w.Series, w.Season, w.Episode, w.Title) is not { } e) { SettingsStore.Log($"{id}: unknown episode {w.Series} / {w.Title}"); return true; }
            if (id == "tvmaze")
                return Done(id, w, await Call(id, HttpMethod.Post, $"scrobble/shows?tvmaze_id={e.Maze}", new JsonArray(new JsonObject
                    { ["season"] = e.Season, ["episode"] = e.Number, ["type"] = 0, ["marked_at"] = new DateTimeOffset(at).ToUnixTimeSeconds() })));
            var ids = new JsonObject();
            if (e.Imdb.Length > 0) ids["imdb"] = e.Imdb;
            if (e.Tvdb > 0) ids["tvdb"] = e.Tvdb;
            var show = new JsonObject { ["title"] = e.Name, ["seasons"] = new JsonArray(new JsonObject { ["number"] = e.Season,
                ["episodes"] = new JsonArray(new JsonObject { ["number"] = e.Number, ["watched_at"] = at.ToString("yyyy-MM-ddTHH:mm:ss.000Z") }) }) };
            if (ids.Count > 0) show["ids"] = ids;
            return Done(id, w, await Call(id, HttpMethod.Post, "sync/history", new JsonObject { ["shows"] = new JsonArray(show) }));
        }
        var film = new JsonObject { ["title"] = w.Title, ["watched_at"] = at.ToString("yyyy-MM-ddTHH:mm:ss.000Z") };
        if (Connected("trakt"))
        {
            // Several films can have the same name: the one that is as long as yours.
            var (s, found) = await Call("trakt", HttpMethod.Get, "search/movie?extended=full&limit=20&query=" + Uri.EscapeDataString(w.Title));
            if (s != HttpStatusCode.OK) return (int)s is >= 400 and < 429;
            var same = (found as JsonArray)?.Select(x => x?["movie"]).FirstOrDefault(m => m != null && w.Title.Equals((string?)m["title"], StringComparison.OrdinalIgnoreCase)
                && Math.Abs(((double?)m["runtime"] ?? -99) - w.Duration / 60) <= 5);
            if (same?["ids"] is JsonObject f)
            {
                var known = new JsonObject();
                foreach (var key in id == "trakt" ? new[] { "trakt", "imdb", "tmdb" } : new[] { "imdb", "tmdb" }) if (f[key] is { } v) known[key] = v.DeepClone();
                film["ids"] = known;
                if (same["year"] is { } year) film["year"] = year.DeepClone();
            }
        }
        // Trakt needs to know which film exactly; Simkl finds it by name.
        if (id == "trakt" && film["ids"] == null) { SettingsStore.Log("trakt: unknown film " + w.Title); return true; }
        return Done(id, w, await Call(id, HttpMethod.Post, "sync/history", new JsonObject { ["movies"] = new JsonArray(film) }));
    }

    private static bool Done(string id, Watched w, (HttpStatusCode Status, JsonNode?) r)
    {
        SettingsStore.Log($"{id}: {(w.Series.Length > 0 ? w.Series + " / " : "")}{w.Title}: {(int)r.Status}");
        return (int)r.Status is < 429; // too many or their error: later
    }

    // ---------- the next episodes ----------

    /// <summary>The next episode of each series on your Trakt and Simkl lists.</summary>
    public static List<Watched> UpNext() { lock (Lock) return Next.Values.SelectMany(x => x).ToList(); }

    private static async Task Loop()
    {
        while (true)
        {
            await OneByOne.WaitAsync();
            try
            {
                List<Waiting> queue;
                lock (Lock) queue = _saved.Queue.ToList();
                foreach (var q in queue)
                {
                    bool done;
                    try { done = q.Undo ? await Unmark(q.Tracker, q.Item) : await Mark(q.Tracker, q.Item); }
                    catch (LoggedOut) { done = false; } // kept until you connect again
                    catch (Exception e) { SettingsStore.Log($"{q.Tracker}: {e.Message}"); done = false; }
                    if (done) { lock (Lock) _saved.Queue.Remove(q); Save(); }
                    await Task.Delay(1100);
                }
                foreach (var id in new[] { "trakt", "simkl" })
                    if (Connected(id))
                        try { await Fetch(id); }
                        catch (LoggedOut) { }
                        catch (Exception e) { SettingsStore.Log($"{id} list: {e.Message}"); }
                if (Connected("trakt"))
                    try { await FetchCalendar(); }
                    catch (LoggedOut) { }
                    catch (Exception e) { SettingsStore.Log("trakt calendar: " + e.Message); }
            }
            catch (Exception e) { SettingsStore.Log("trackers: " + e); }
            finally { OneByOne.Release(); }
            await Wake.WaitAsync(TimeSpan.FromMinutes(20)); // sooner after something was finished
        }
    }

    private static async Task Fetch(string id)
    {
        // First ask whether anything changed: the list itself is large.
        var (s, activity) = await Call(id, HttpMethod.Get, id == "trakt" ? "sync/last_activities" : "sync/activities");
        var all = (string?)(activity?["all"] as JsonValue) ?? "";
        lock (Lock) if (s != HttpStatusCode.OK || all.Length > 0 && Stamp.GetValueOrDefault(id) == all) return;
        var list = new List<Watched>();
        var (status, r) = await Call(id, HttpMethod.Get, id == "trakt" ? "sync/progress/up_next?limit=40" : "sync/all-items/shows/watching?next_watch_info=yes");
        if (status != HttpStatusCode.OK) { SettingsStore.Log($"{id} list: {(int)status}"); return; }
        foreach (var x in (id == "trakt" ? r : r?["shows"]) as JsonArray ?? new JsonArray())
        {
            if (x?["show"] is not { } show || (string?)show["title"] is not { } name) continue;
            var next = id == "trakt" ? x["progress"]?["next_episode"] : x["next_to_watch_info"];
            if (next is not JsonObject || (int?)next[id == "trakt" ? "number" : "episode"] is not { } number) continue;
            int season = (int?)next["season"] ?? 1;
            var when = id == "trakt" ? (string?)x["progress"]?["last_watched_at"] : (string?)x["last_watched_at"];
            var slug = (string?)show["ids"]?["slug"] ?? "";
            list.Add(new Watched
            {
                Service = id, Series = name, Title = (string?)next["title"] is { Length: > 0 } t ? t : "Episode " + number, Season = season, Episode = number,
                Url = id == "trakt" ? $"https://trakt.tv/shows/{Uri.EscapeDataString(slug)}/seasons/{season}/episodes/{number}"
                    : $"https://simkl.com/tv/{(int?)show["ids"]?["simkl"]}/{Uri.EscapeDataString(slug)}",
                At = DateTime.TryParse(when, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue,
            });
        }
        lock (Lock) { if (!Connected(id)) return; Next[id] = list; Stamp[id] = all; }
        Changed?.Invoke();
    }

    // ---------- the episodes that come out soon ----------

    /// <summary>An episode of a series you follow at Trakt, with the moment it comes out.</summary>
    public sealed record Coming(string Series, string Title, int Season, int Episode, DateTime Airs, string Url)
    {
        internal string Key => $"{Series}|{Season}|{Episode}".ToLowerInvariant();
    }

    private static List<Coming> _calendar = new();
    private static DateTime _calendarAt;
    private static string _calendarStamp = "";

    private const int NewFor = 7;

    /// <summary>An episode you did not start yet that came out in the last days.</summary>
    internal static bool IsNew(Watched w)
    {
        if (w.Position > 60) return false;
        lock (Lock) return _calendar.Any(c => c.Airs <= DateTime.UtcNow && c.Season == w.Season && c.Episode == w.Episode && c.Series.Equals(w.Series, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TraktOn => Connected("trakt");

    /// <summary>The first one of every series, soonest first; what came out today stays until midnight.</summary>
    public static List<Coming> Upcoming()
    {
        lock (Lock) return _calendar.Where(c => c.Airs.ToLocalTime().Date >= DateTime.Today).OrderBy(c => c.Airs).DistinctBy(c => c.Series.ToLowerInvariant()).ToList();
    }

    private static async Task FetchCalendar()
    {
        string stamp;
        lock (Lock) stamp = Stamp.GetValueOrDefault("trakt", "");
        // Again after a few hours, or when you started another series.
        if (DateTime.UtcNow - _calendarAt < TimeSpan.FromHours(3) && stamp == _calendarStamp) return;
        var (status, r) = await Call("trakt", HttpMethod.Get, $"calendars/my/shows/{DateTime.UtcNow.AddDays(-NewFor):yyyy-MM-dd}/33");
        if (status != HttpStatusCode.OK) { SettingsStore.Log($"trakt calendar: {(int)status}"); return; }
        var list = new List<Coming>();
        foreach (var x in r as JsonArray ?? [])
        {
            if ((string?)x?["show"]?["title"] is not { } name || (int?)x["episode"]?["number"] is not { } number || (int?)x["episode"]?["season"] is not { } season) continue;
            if (!DateTime.TryParse((string?)x["first_aired"], null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var airs)) continue;
            var slug = (string?)x["show"]!["ids"]?["slug"] ?? "";
            list.Add(new Coming(name, (string?)x["episode"]!["title"] ?? "", season, number, airs, $"https://trakt.tv/shows/{Uri.EscapeDataString(slug)}/seasons/{season}/episodes/{number}"));
        }
        SettingsStore.Log($"trakt calendar: {list.Count} episodes");
        lock (Lock) (_calendar, _calendarAt, _calendarStamp) = (list, DateTime.UtcNow, stamp);
        Changed?.Invoke();
    }
}
