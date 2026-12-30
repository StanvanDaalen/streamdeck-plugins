using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>
/// Optional Spotify account link through the Web API, with the user's own Client ID (Spotify only lets
/// Development Mode apps serve 5 users, so everyone makes their own app). Login is PKCE: no client secret.
/// Gives the liked state of the current song, liking without keyboard shortcuts, the user's playlists and
/// starting a playlist. The refresh token is kept encrypted for this Windows user (DPAPI).
/// </summary>
internal sealed partial class SpotifyApi
{
    public const int Port = 8971;
    public const string RedirectUri = "http://127.0.0.1:8971/callback";
    private const string Scopes = "user-library-read user-library-modify playlist-read-private playlist-read-collaborative " +
                                  "user-read-currently-playing user-read-playback-state user-modify-playback-state " +
                                  "playlist-modify-public playlist-modify-private";
#if TEST
    private static readonly string Api = Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_API") ?? "http://127.0.0.1:9";
#else
    private const string Api = "https://api.spotify.com/v1";
#endif

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly string File_ = Path.Combine(
        Log.Dir, "account.dat");

    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly ApiCooldown _cooldown = new();
    private static readonly string CooldownFile = Path.Combine(Path.GetDirectoryName(File_)!, "api-cooldown.json");
    public bool RateLimited => _cooldown.Active(DateTimeOffset.UtcNow);
    public string? StatusMessage => RateLimited
        ? $"Spotify API quota/rate limit reached. Requests are paused until {_cooldown.Until.LocalDateTime:g}. Signing in again will not reset the limit."
        : null;

    private void SaveCooldown()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CooldownFile)!);
            File.WriteAllText(CooldownFile, new JsonObject { ["until"] = _cooldown.Until, ["seconds"] = _cooldown.Delay.TotalSeconds }.ToJsonString());
        }
        catch (Exception e) { Log.Write("quota storage: " + e.Message); }
    }

    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _clientId, _refresh, _access, _userId;
    private DateTime _expires = DateTime.MinValue;
    private CancellationTokenSource? _login;

    public string? Name { get; private set; }
    public string? ClientId => _clientId;
    public bool LoggedIn => _refresh != null;
    public bool LoggingIn => _login != null;

    public SpotifyApi()
    {
#if TEST
        if (Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_API") != null) { _refresh = _clientId = "test"; _userId = "me"; Name = "Test"; return; }
#endif
        Load();
        try
        {
            if (!File.Exists(CooldownFile)) return;
            var o = JsonNode.Parse(File.ReadAllText(CooldownFile));
            _cooldown.Until = o!["until"]!.GetValue<DateTimeOffset>();
            _cooldown.Delay = TimeSpan.FromSeconds(o["seconds"]!.GetValue<double>());
        }
        catch (Exception e) { Log.Write("quota storage: " + e.Message); }
    }

    // ---------- storage ----------

    private void Load()
    {
        try
        {
            if (!File.Exists(File_)) return;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(File_), null, DataProtectionScope.CurrentUser);
            var o = JsonNode.Parse(Encoding.UTF8.GetString(bytes))!.AsObject();
            _clientId = (string?)o["clientId"];
            _refresh = (string?)o["refresh"];
            _userId = (string?)o["userId"];
            Name = (string?)o["name"];
        }
        catch (Exception e) { Log.Write("account: could not read: " + e.Message); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            var json = new JsonObject { ["clientId"] = _clientId, ["refresh"] = _refresh, ["userId"] = _userId, ["name"] = Name }.ToJsonString();
            File.WriteAllBytes(File_, ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) { Log.Write("account: could not save: " + e.Message); }
    }

    public void Logout()
    {
        _login?.Cancel();
        _refresh = _access = _userId = Name = null;
        _expires = DateTime.MinValue;
        try { File.Delete(File_); } catch { }
        Log.Write("account: logged out");
    }

    // ---------- login ----------

    /// <summary>Opens the Spotify login in the browser and waits (up to 3 minutes) for the answer on 127.0.0.1.</summary>
    public async Task<string?> LoginAsync(string clientId, Func<Task>? browserOpened = null)
    {
        if (RateLimited) return StatusMessage;
        clientId = clientId.Trim();
        if (clientId.Length < 20) return "Fill in the Client ID of your Spotify app first.";
        _login?.Cancel();
        var cts = _login = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, Port);
            listener.Start();

            var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(16));
            var url = "https://accounts.spotify.com/authorize?response_type=code" +
                      "&client_id=" + Uri.EscapeDataString(clientId) +
                      "&scope=" + Uri.EscapeDataString(Scopes) +
                      "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                      "&code_challenge_method=S256&code_challenge=" + challenge +
                      "&state=" + state;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            if (browserOpened != null) await browserOpened();

            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(cts.Token);
                var (path, query) = await ReadRequest(client, cts.Token);
                if (path != "/callback") { await Reply(client, 404, "Not found"); continue; }
                if (query.GetValueOrDefault("state") != state) { await Reply(client, 400, "This login was not started by the Stream Deck plugin."); continue; }
                if (query.TryGetValue("error", out var err))
                {
                    await Reply(client, 200, "Login cancelled. You can close this tab.");
                    return err == "access_denied" ? "Login cancelled." : "Spotify said: " + err;
                }
                var code = query.GetValueOrDefault("code");
                if (code == null) { await Reply(client, 400, "No code from Spotify."); continue; }

                var token = await PostToken(new()
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri,
                    ["client_id"] = clientId, ["code_verifier"] = verifier,
                });
                if (token == null)
                {
                    await Reply(client, 200, "Login failed. Check the Client ID and the Redirect URI of your Spotify app, then try again.");
                    return "Login failed: check the Client ID and the Redirect URI of your app.";
                }
                _clientId = clientId;
                ApplyToken(token);
                var me = await Get("/me");
                _userId = (string?)me?["id"];
                Name = (string?)me?["display_name"] ?? _userId;
                if (me == null)
                {
                    var status = LastStatus;
                    var message = StatusMessage ?? (status switch
                    {
                        403 => "Spotify denied access (403). Check the app owner's Premium subscription and this account's access under User Management.",
                        401 => "Spotify rejected the login (401). Please sign in again.",
                        _ => $"Spotify profile could not be loaded (HTTP {status}). Please try again later.",
                    });
                    if (status is 401 or 403) Logout();
                    else Save(); // Keep a valid grant through temporary API/network failures.
                    await Reply(client, 200, WebUtility.HtmlEncode(message));
                    return message;
                }
                Save();
                await Reply(client, 200, "Logged in as " + WebUtility.HtmlEncode(Name) + ". You can close this tab and go back to Stream Deck.");
                Log.Write("account: logged in as " + Name);
                return null;
            }
        }
        catch (OperationCanceledException) { return LoggedIn ? null : "Login timed out or was stopped."; }
        catch (SocketException) { return $"Port {Port} is in use by another program."; }
        catch (Exception e) { Log.Write("login: " + e); return "Login failed: " + e.Message; }
        finally
        {
            listener?.Stop();
            if (_login == cts) _login = null;
            cts.Dispose();
        }
    }

    private static async Task<(string Path, Dictionary<string, string> Query)> ReadRequest(TcpClient client, CancellationToken ct)
    {
        var stream = client.GetStream();
        var buf = new byte[8192];
        int n = await stream.ReadAsync(buf, ct);
        var line = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0]; // GET /callback?code=...&state=... HTTP/1.1
        var target = line.Split(' ').ElementAtOrDefault(1) ?? "/";
        var q = target.IndexOf('?');
        var path = q < 0 ? target : target[..q];
        var query = new Dictionary<string, string>();
        if (q >= 0)
            foreach (var part in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0) query[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            }
        return (path, query);
    }

    private static async Task Reply(TcpClient client, int status, string text)
    {
        var html = "<!DOCTYPE html><meta charset=utf-8><title>Better Spotify</title>" +
                   "<body style=\"background:#121212;color:#fff;font:16px Segoe UI,sans-serif;display:grid;place-items:center;height:90vh\">" +
                   "<p>" + text + "</p></body>";
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        var s = client.GetStream();
        await s.WriteAsync(head);
        await s.WriteAsync(body);
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<JsonObject?> PostToken(Dictionary<string, string> form)
    {
        try
        {
            using var r = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
            var text = await r.Content.ReadAsStringAsync();
            if (!r.IsSuccessStatusCode) { Log.Write($"token: {(int)r.StatusCode} {text}"); return null; }
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception e) { Log.Write("token: " + e.Message); return null; }
    }

    private void ApplyToken(JsonObject t)
    {
        _access = (string?)t["access_token"];
        _expires = DateTime.UtcNow.AddSeconds(((int?)t["expires_in"] ?? 3600) - 60);
        if ((string?)t["scope"] is { } scope) _scope = scope;
        if ((string?)t["refresh_token"] is { } r) _refresh = r; // Spotify may hand out a new refresh token
    }

    private async Task<string?> Token()
    {
#if TEST
        if (_refresh == "test") return "test";
#endif
        if (_refresh == null || _clientId == null) return null;
        await _tokenLock.WaitAsync();
        try
        {
            if (_access != null && DateTime.UtcNow < _expires) return _access;
            var t = await PostToken(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = _refresh, ["client_id"] = _clientId });
            if (t == null) return null;
            var old = _refresh;
            ApplyToken(t);
            if (_refresh != old) Save();
            return _access;
        }
        finally { _tokenLock.Release(); }
    }

    // ---------- requests ----------

    /// <summary>Last HTTP status of a request; 0 when it could not be sent.</summary>
    public int LastStatus { get; private set; }

    private async Task<JsonNode?> Send(HttpMethod method, string path, JsonObject? body = null)
    {
        await _requestLock.WaitAsync();
        try
        {
            if (RateLimited) { LastStatus = 429; return null; }
            var token = await Token();
            if (token == null) { LastStatus = 401; return null; }
            using var req = new HttpRequestMessage(method, Api + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var r = await Http.SendAsync(req);
            LastStatus = (int)r.StatusCode;
            var text = await r.Content.ReadAsStringAsync();
            if (r.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _cooldown.Observe(r.Headers.RetryAfter, text.Contains("QUOTA_EXCEEDED", StringComparison.Ordinal), DateTimeOffset.UtcNow);
                SaveCooldown();
                Log.Write(StatusMessage!);
            }
            if (!r.IsSuccessStatusCode) { Log.Write($"api {method} {path}: {LastStatus} {Trim(text)}"); return null; }
            if (_cooldown.Delay != TimeSpan.Zero) { _cooldown.Reset(); SaveCooldown(); }
            if (text.Length == 0) return new JsonObject();
            // Player commands may answer with plain text instead of JSON: that is a success too.
            try { return JsonNode.Parse(text) ?? new JsonObject(); }
            catch (System.Text.Json.JsonException) when (method != HttpMethod.Get) { return new JsonObject(); }
        }
        catch (Exception e) { LastStatus = 0; Log.Write($"api {method} {path}: {e.Message}"); return null; }
        finally { _requestLock.Release(); }
    }

    private static string Trim(string s) => s.Length > 200 ? s[..200] : s;

    private Task<JsonNode?> Get(string path) => Send(HttpMethod.Get, path);

    /// <summary>Spotify URI of the song that plays now (spotify:track:...), or null.</summary>
    public async Task<string?> CurrentTrackUri() => (await CurrentTrack()).Uri;

    /// <summary>URI and name of what Spotify's servers say plays now (they can lag a moment behind the app).</summary>
    public async Task<(string? Uri, string? Name)> CurrentTrack()
    {
        var (uri, linked, name) = await CurrentTrackFull();
        return (uri, name);
    }

    /// <summary>
    /// Also the track it was linked from: Spotify plays another release of a song than the one in a playlist
    /// when that one is not available in your country, and Liked Songs holds the one from the playlist.
    /// </summary>
    public async Task<(string? Uri, string? LinkedFrom, string? Name)> CurrentTrackFull()
    {
        // The whole player state instead of only what plays: the same request also tells Spotify's volume, so the dial
        // does not need a request of its own for it.
        var n = await Get("/me/player?market=from_token");
        PlayingIsrc = (string?)n?["item"]?["external_ids"]?["isrc"];
        PlayerVolumeSeen = (int?)n?["device"]?["volume_percent"];
        if (n?["device"] != null) Restricted = (bool?)n["device"]!["is_restricted"] == true;
        PlayingYear = (string?)n?["item"]?["album"]?["release_date"] is { Length: >= 4 } date ? date[..4] : null;
        PlayingCover = (string?)((n?["item"]?["album"]?["images"] ?? n?["item"]?["images"]) as JsonArray)?.FirstOrDefault()?["url"];
        if (n?["item"] != null) PlayingFrom = (string?)n["context"]?["uri"];
        return ((string?)n?["item"]?["uri"], (string?)n?["item"]?["linked_from"]?["uri"], (string?)n?["item"]?["name"]);
    }

    /// <summary>Spotify's volume as <see cref="CurrentTrackFull"/> found it last; null without an active device.</summary>
    public int? PlayerVolumeSeen { get; private set; }

    /// <summary>The largest cover (640 px) of what <see cref="CurrentTrackFull"/> found last.</summary>
    public string? PlayingCover { get; private set; }

    /// <summary>The year its album came out.</summary>
    public string? PlayingYear { get; private set; }

    /// <summary>The playlist or album the music comes from, as last seen or started; "liked" for Liked Songs. Null when not known.</summary>
    public string? PlayingFrom
    {
        get => _playingFrom;
        private set => _playingFrom = value != null && value.StartsWith("spotify:user:", StringComparison.Ordinal) && value.EndsWith(":collection", StringComparison.Ordinal) ? "liked" : value;
    }
    private string? _playingFrom;

    /// <summary>ISRC (the recording, the same on every release of it) of what <see cref="CurrentTrackFull"/> found last.</summary>
    public string? PlayingIsrc { get; private set; }

    /// <summary>One page of Liked Songs (newest first) and how many there are; null when Spotify did not answer.</summary>
    public async Task<(int Total, List<SavedTrack> Items)?> SavedTracks(int offset)
    {
        var n = await Get($"/me/tracks?limit=50&offset={offset}"); // no market: the release you liked, not the one played in your country
        if (n?["items"] is not JsonArray items) return null;
        var list = new List<SavedTrack>();
        foreach (var i in items)
        {
            var t = i?["track"];
            if ((string?)t?["uri"] is not { } uri) continue;
            var artists = (t["artists"] as JsonArray)?.Select(x => (string?)x?["name"] ?? "").ToArray() ?? Array.Empty<string>();
            list.Add(new SavedTrack(uri, (string?)t["name"] ?? "", artists, (string?)t["external_ids"]?["isrc"]));
        }
        return ((int?)n["total"] ?? list.Count, list);
    }

    /// <summary>Volume of Spotify's own slider on the active device (0-100), or null without an active device.</summary>
    public async Task<int?> PlayerVolume()
    {
        var n = await Get("/me/player");
        if (n?["device"] != null) Restricted = (bool?)n["device"]!["is_restricted"] == true;
        return (int?)n?["device"]?["volume_percent"];
    }

    /// <summary>The music plays on a speaker that Spotify lets no other program control, such as Sonos.</summary>
    public bool Restricted { get; set; }

    public async Task<bool> SetPlayerVolume(int percent) =>
        await Send(HttpMethod.Put, "/me/player/volume?volume_percent=" + Math.Clamp(percent, 0, 100)) != null;

    public async Task<bool?> IsSaved(string uri) => (await AreSaved(new[] { uri }))?[0];

    /// <summary>For each URI whether it is in the library, in the same order; null when Spotify did not answer.</summary>
    public async Task<bool[]?> AreSaved(IReadOnlyList<string> uris)
    {
        var n = await Get("/me/library/contains?uris=" + Uri.EscapeDataString(string.Join(',', uris)));
        if (n is not JsonArray a || a.Count != uris.Count) return null;
        return a.Select(x => x is JsonValue v && v.TryGetValue(out bool b) && b).ToArray();
    }

    /// <summary>
    /// Songs with this title by this artist, for when Spotify's servers do not say what plays (paused for a while,
    /// private session). The same song can exist several times (single, album, remaster), so a few matches come back.
    /// </summary>
    public async Task<List<string>> FindTracks(string title, string artist)
    {
        var list = new List<string>();
        var firstArtist = artist.Split(new[] { ',', '&' }, StringSplitOptions.TrimEntries)[0];
        // "(feat. Pitbull)" or "- Remastered 2011" in the title makes Spotify's search miss releases that write it otherwise.
        var bare = System.Text.RegularExpressions.Regex.Replace(title, @"\s*(\((feat|ft|with)\.?[^)]*\)|\[[^\]]*\]|\s-\s.*)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        if (bare.Length == 0) bare = title;
        var q = Uri.EscapeDataString($"track:{bare} artist:{firstArtist}");
        var n = await Get($"/search?type=track&limit=10&q={q}");
        if (n?["tracks"]?["items"] is not JsonArray items) return list;
        foreach (var t in items)
        {
            var name = (string?)t?["name"];
            var artists = (t?["artists"] as JsonArray)?.Select(x => (string?)x?["name"] ?? "").ToList() ?? new();
            if ((string?)t?["uri"] is { } uri && (Same(name, title) || Same(name, bare)) && artists.Any(x => Same(x, firstArtist)) && list.Count < 16)
                list.Add(uri);
        }
        return list;
    }

    /// <summary>Windows and the Web API can write a name slightly differently; compare letters and digits only.</summary>
    public static bool Same(string? a, string b)
    {
        static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (a == null) return false;
        string x = Norm(a), y = Norm(b);
        return x == y || (x.Length > 3 && y.Length > 3 && (x.StartsWith(y) || y.StartsWith(x)));
    }

    /// <summary>Adds the song to Liked Songs, or takes it out.</summary>
    public async Task<bool> SetSaved(string uri, bool saved)
    {
        var method = saved ? HttpMethod.Put : HttpMethod.Delete;
        if (await Send(method, "/me/library?uris=" + Uri.EscapeDataString(uri)) != null) return true;
        if (LastStatus is not (400 or 405 or 415)) return false;
        // The guide shows the URIs in the body; the reference in the query. Try the other one too.
        return await Send(method, "/me/library", new JsonObject { ["uris"] = new JsonArray(uri) }) != null;
    }

    public async Task<List<(string Name, string Uri, string? Image, bool Own)>> Playlists()
    {
        var list = new List<(string, string, string?, bool)>();
        for (int offset = 0; offset < 500; offset += 50)
        {
            var n = await Get($"/me/playlists?limit=50&offset={offset}");
            if (n?["items"] is not JsonArray items) break;
            foreach (var p in items)
                if ((string?)p?["uri"] is { } uri) list.Add(((string?)p["name"] ?? "Playlist", uri, Image(p["images"]),
                    (bool?)p["collaborative"] == true || _userId != null && (string?)p["owner"]?["id"] == _userId));
            if (items.Count < 50) break;
        }
        return list;
    }

    /// <summary>The smallest cover of at least 120 px (Spotify lists the largest first).</summary>
    private static string? Image(JsonNode? images)
    {
        if (images is not JsonArray a || a.Count == 0) return null;
        string? pick = (string?)a[0]?["url"];
        foreach (var i in a)
            if ((int?)i?["width"] is not int w || w >= 120) pick = (string?)i?["url"] ?? pick;
        return pick;
    }

    /// <summary>Starts a playlist (or "liked" for Liked Songs). False when Spotify has no active device or refuses.</summary>
    public async Task<bool> Play(string uri)
    {
        if (await ContextUri(uri) is not { } context) return false;
        if (!await PlayBody(new JsonObject { ["context_uri"] = context })) return false;
        PlayingFrom = context;
        return true;
    }

    /// <summary>"liked" as the address Spotify's servers use for Liked Songs; other addresses as they are.</summary>
    private async Task<string?> ContextUri(string uri)
    {
        if (uri != "liked") return uri;
        if (_userId == null)
        {
            var me = await Get("/me");
            _userId = (string?)me?["id"];
            Name = (string?)me?["display_name"] ?? _userId;
            if (_userId == null) return null;
            Save();
        }
        return $"spotify:user:{_userId}:collection";
    }

    /// <summary>Name and cover of a playlist from its link, without login (Spotify's public oEmbed).</summary>
    public static async Task<(string? Name, string? Image)> PublicInfo(string link)
    {
        try
        {
            var url = link.StartsWith("spotify:") ? "https://open.spotify.com/" + string.Join('/', link.Split(':').Skip(1)) : link;
            var n = JsonNode.Parse(await Http.GetStringAsync("https://open.spotify.com/oembed?url=" + Uri.EscapeDataString(url)));
            return ((string?)n?["title"], (string?)n?["thumbnail_url"]);
        }
        catch { return (null, null); }
    }

    public static async Task<byte[]?> Download(string url)
    {
        try { return await Http.GetByteArrayAsync(url); }
        catch (Exception e) { Log.Write("download: " + e.Message); return null; }
    }
}

/// <summary>Playlist covers for "Show playlists", loaded once and kept in memory.</summary>
internal static class PlaylistCovers
{
    private static readonly Dictionary<string, string?> Cache = new();
    private static readonly HashSet<string> Loading = new();

    /// <summary>The cover now, or null while it loads (then <paramref name="loaded"/> runs).</summary>
    public static string? Get(ListItem item, Func<Task> loaded, int size = 76)
    {
        if (item.Uri == "liked") return "imgs/liked-songs.svg";
        if (item.Uri.Length == 0) return null;
        string uri = item.CoverKey + "|" + size;
        lock (Cache)
        {
            if (Cache.TryGetValue(uri, out var v)) return v;
            if (Cache.Count > 400) Cache.Clear(); // queue and search covers come and go
            if (!Loading.Add(uri)) return null;
        }
        _ = Task.Run(async () =>
        {
            string? cover = null;
            try
            {
                var url = string.IsNullOrEmpty(item.Image) ? (await SpotifyApi.PublicInfo(item.Uri)).Image : item.Image;
                if (url != null && await SpotifyApi.Download(url) is { } bytes)
                {
                    using var ms = new MemoryStream(bytes);
                    cover = SpotifyMedia.Cover(ms, size);
                }
            }
            finally
            {
                lock (Cache) { Cache[uri] = cover; Loading.Remove(uri); }
            }
            await loaded();
        });
        return null;
    }
}
