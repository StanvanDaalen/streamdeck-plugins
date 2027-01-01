using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>How the plugin reaches Discord, saved in discord.json; the secret and tokens are encrypted for this Windows user.</summary>
public sealed class DiscordLogin
{
    /// <summary>"rpc": logged in through your own Discord application. "keys": presses Discord keybinds (mute and deafen only).</summary>
    public string Mode { get; set; } = "rpc";
    public string ClientId { get; set; } = "";
    public string Secret { get; set; } = "";
    public string Refresh { get; set; } = "";
    public string Access { get; set; } = "";
    public DateTime Expires { get; set; }
    public string User { get; set; } = "";
    /// <summary>What you allowed the app to do (from before screen share and camera: empty).</summary>
    public string Scopes { get; set; } = "";
}

/// <summary>Someone in your voice call: their name, picture, the volume you hear them at, and whether you muted them.</summary>
public sealed record DiscordMember(string Id, string Name, string? Avatar, int Volume, bool Muted, bool SelfMute, bool SelfDeaf);

public sealed class DiscordException(string message) : Exception(message);

/// <summary>
/// Discord's local RPC link (the named pipe discord-ipc-0): the same link Discord's own Stream Deck plugin uses. You log in
/// once with your own Discord application (Client ID and Secret); after that the plugin mutes, deafens, joins and leaves
/// calls, sets volumes and follows who is in your call and who is talking.
/// </summary>
public static class DiscordRpc
{
    private const string Api = "https://discord.com/api/oauth2/token";
    private const string Redirect = "http://localhost";
    private static readonly string[] BaseScopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
    private static readonly string[] MediaScopes = { "rpc.video.read", "rpc.video.write", "rpc.screenshare.read", "rpc.screenshare.write" };
    private static readonly string FilePath = Path.Combine(Store.Dir, "discord.json");
    private static readonly object FileLock = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Another name for tests.</summary>
    private static string PipeName => Environment.GetEnvironmentVariable("STAN_DISCORD_PIPE") is { Length: > 0 } s ? s : "discord-ipc-";
    private static NamedPipeClientStream? _pipe;
    private static readonly SemaphoreSlim ConnectLock = new(1, 1), WriteLock = new(1, 1);
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> Pending = new();
    private static bool _ready;
    private static DateTime _retryAfter;

    /// <summary>Raised (on a background thread) whenever something Discord shows changed: voice settings, call, people, talking.</summary>
    public static event Action? Changed;

    public static string Status { get; private set; } = "Not connected";
    public static bool Connected => _ready && _pipe?.IsConnected == true;
    public static string? UserId { get; private set; }
    public static string? UserName { get; private set; }
    public static string? UserAvatar { get; private set; }
    public static JsonObject? Voice { get; private set; }
    public static string? ChannelId { get; private set; }
    public static string? ChannelName { get; private set; }
    public static string? GuildId { get; private set; }
    /// <summary>The logo of the server the call is in (a cdn.discordapp.com address), or null.</summary>
    public static string? GuildIcon { get; private set; }
    private static readonly ConcurrentDictionary<string, DiscordMember> MembersById = new();
    /// <summary>Who came first, so nobody changes places while you look for them.</summary>
    private static readonly ConcurrentDictionary<string, int> Joined = new();
    private static int _joins;
    private static readonly ConcurrentDictionary<string, bool> SpeakingIds = new();
    /// <summary>Everyone's name in Discord (their server nickname, display name or username), also when you renamed them.</summary>
    private static readonly ConcurrentDictionary<string, string> DiscordNames = new();
    public static string? DiscordName(string id) => DiscordNames.GetValueOrDefault(id);

    /// <summary>Your own name for someone; empty goes back to their Discord name.</summary>
    public static void Rename(string id, string nick)
    {
        var discord = DiscordName(id) ?? Nicknames.List().FirstOrDefault(x => x.Id == id).Entry?.Discord ?? nick;
        Nicknames.Set(id, nick, discord);
        var shown = Nicknames.Get(id) ?? discord;
        if (MembersById.TryGetValue(id, out var m)) MembersById[id] = m with { Name = shown };
        if (id == UserId) UserName = shown;
        Changed?.Invoke();
    }

    /// <summary>The people in your call (you not included), in the order they joined.</summary>
    public static List<DiscordMember> Members => MembersById.Values.Where(m => m.Id != UserId)
        .OrderBy(m => Joined.GetValueOrDefault(m.Id, int.MaxValue)).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
    public static DiscordMember? Member(string id) => MembersById.GetValueOrDefault(id);
    public static bool Speaking(string id) => SpeakingIds.ContainsKey(id);

    public static bool SelfMute => Voice?["mute"]?.GetValue<bool>() ?? false;
    public static bool SelfDeaf => Voice?["deaf"]?.GetValue<bool>() ?? false;
    public static int InputVolume => (int)Math.Round(Voice?["input"]?["volume"]?.GetValue<double>() ?? 0);
    public static int OutputVolume => (int)Math.Round(Voice?["output"]?["volume"]?.GetValue<double>() ?? 0);
    public static bool Flag(string name) => name == "noise_suppression"
        ? Voice?["noise_suppression"]?.GetValue<bool>() ?? false
        : Voice?[name]?.GetValue<bool>() ?? false;
    /// <summary>You share your screen, or your camera is on.</summary>
    public static bool Sharing { get; private set; }
    public static bool Camera { get; private set; }
    /// <summary>The game you share; null for a screen or another window.</summary>
    public static int? SharePid { get; private set; }
    /// <summary>You allowed the app to switch screen share and camera (a login from before that has to be done again once).</summary>
    public static bool MediaAllowed { get; private set; }
    public static bool PushToTalk => Voice?["mode"]?["type"]?.GetValue<string>() == "PUSH_TO_TALK";

    // ---------- saved login ----------

    public static DiscordLogin Load()
    {
        lock (FileLock)
        {
            try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<DiscordLogin>(File.ReadAllText(FilePath)) ?? new() : new(); }
            catch { return new(); }
        }
    }

    public static void Save(DiscordLogin login)
    {
        lock (FileLock)
        {
            Directory.CreateDirectory(Store.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(login, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    internal static string Protect(string plain) => plain.Length == 0 ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    internal static string Unprotect(string stored)
    {
        if (stored.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    /// <summary>Saves a new Client ID and/or Secret (an empty secret keeps the saved one) and forgets the old login.</summary>
    public static void SetApplication(string clientId, string secret)
    {
        var login = Load();
        bool changed = clientId.Trim() != login.ClientId || secret.Length > 0;
        login.ClientId = clientId.Trim();
        if (secret.Length > 0) login.Secret = Protect(secret.Trim());
        if (changed) { login.Access = login.Refresh = login.User = ""; login.Expires = default; }
        Save(login);
        if (changed) Disconnect("Not logged in");
    }

    public static void LogOut()
    {
        var login = Load();
        login.Access = login.Refresh = login.User = "";
        login.Expires = default;
        Save(login);
        Disconnect("Logged out");
    }

    public static void SetMode(string mode)
    {
        var login = Load();
        login.Mode = mode == "keys" ? "keys" : "rpc";
        Save(login);
        if (login.Mode == "keys") Disconnect("Using keybinds");
    }

    // ---------- connecting ----------

    /// <summary>
    /// Connects and logs in when needed. Interactive (the Log in button): Discord asks you to allow the app. Otherwise only
    /// a saved login is used, and a failed attempt is not repeated for a few seconds. Again: Discord asks once more, also
    /// while you are logged in; the old login stays until you allowed the new one.
    /// </summary>
    public static async Task<bool> EnsureAsync(bool interactive = false, bool again = false)
    {
        if (Connected && !again) return true;
        if (!interactive && DateTime.UtcNow < _retryAfter) return false;
        await ConnectLock.WaitAsync();
        string step = "start";
        try
        {
            if (Connected && !again) return true;
            Close();
            var login = Load();
            if (login.Mode == "keys") { Status = "Using keybinds"; return false; }
            var secret = Unprotect(login.Secret);
            if (login.ClientId.Length == 0 || secret.Length == 0) { Status = "Enter your Client ID and Secret"; return Fail(); }
            step = "connect";
            if (!await OpenPipe(login.ClientId)) return Fail();
            _ = Task.Run(ReadLoop);

            var access = !again && login.Expires > DateTime.UtcNow.AddHours(1) ? Unprotect(login.Access) : "";
            bool refreshed = false;
            step = "token";
            if (!again && access.Length == 0 && login.Refresh.Length > 0) { access = await Token(login, secret, "refresh_token", Unprotect(login.Refresh)); refreshed = true; }
            if (access.Length == 0)
            {
                if (!interactive) { Status = "Not logged in"; Close(); return Fail(); }
                step = "authorize";
                access = await Authorize(login, secret);
            }
            step = "authenticate";
            JsonObject auth;
            try { auth = await Request("AUTHENTICATE", new JsonObject { ["access_token"] = access }); }
            catch (DiscordException) when (!refreshed && login.Refresh.Length > 0)
            {
                access = await Token(login, secret, "refresh_token", Unprotect(login.Refresh));
                auth = await Request("AUTHENTICATE", new JsonObject { ["access_token"] = access });
            }
            var user = auth["data"]?["user"];
            UserId = user?["id"]?.GetValue<string>();
            var discordName = user?["global_name"]?.GetValue<string>() ?? user?["username"]?.GetValue<string>();
            if (UserId != null && discordName != null) DiscordNames[UserId] = discordName;
            UserName = (UserId != null ? Nicknames.Get(UserId) : null) ?? discordName;
            UserAvatar = user?["avatar"]?.GetValue<string>();
            login = Load();
            login.User = discordName ?? "";
            Save(login);
            _ready = true;
            Status = "Logged in as " + (discordName ?? "you");
            Store.Log("discord: " + Status);

            step = "voice settings";
            await Subscribe("VOICE_SETTINGS_UPDATE");
            await Subscribe("VOICE_CHANNEL_SELECT");
            Sharing = Camera = false; SharePid = null;
            MediaAllowed = MediaScopes.All(login.Scopes.Split(' ').Contains);
            if (MediaAllowed)
                foreach (var e in new[] { "VIDEO_STATE_UPDATE", "SCREENSHARE_STATE_UPDATE" })
                    try { await Subscribe(e); }
                    catch (DiscordException x) { Store.Log($"discord: {e}: {x.Message}"); }
            Voice = (await Request("GET_VOICE_SETTINGS"))["data"] as JsonObject;
            var selected = (await Request("GET_SELECTED_VOICE_CHANNEL"))["data"] as JsonObject;
            await SetChannel(selected);
            Changed?.Invoke();
            return true;
        }
        catch (Exception e)
        {
            Status = e switch
            {
                DiscordException or TimeoutException or IOException => e.Message,
                OperationCanceledException when step is "token" or "authorize" => "discord.com did not answer; check your internet and try again",
                OperationCanceledException => "Discord did not answer; try again",
                HttpRequestException => "Could not reach discord.com; check your internet",
                _ => "Discord: " + e.Message,
            };
            Store.Log($"discord connect failed at {step}: {e.GetType().Name}: {e.Message}");
            Close();
            return Fail();
        }
        finally { ConnectLock.Release(); }
    }

    private static bool Fail()
    {
        _retryAfter = DateTime.UtcNow.AddSeconds(5);
        Changed?.Invoke();
        return false;
    }

    /// <summary>Finds the Discord that answers: another program (or a stuck old Discord) can hold one of the
    /// discord-ipc pipes without answering, so each pipe gets a handshake and the first that says READY is used.</summary>
    private static async Task<bool> OpenPipe(string clientId)
    {
        bool any = false;
        string? refused = null;
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", PipeName + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { await pipe.ConnectAsync(300); }
            catch { pipe.Dispose(); continue; }
            any = true;
            try
            {
                _pipe = pipe;
                await WriteFrame(0, new JsonObject { ["v"] = 1, ["client_id"] = clientId });
                var hello = await ReadFrame(pipe, TimeSpan.FromSeconds(8));
                if (hello.Op != 2 && hello.Json?["evt"]?.GetValue<string>() == "READY") return true;
                refused = hello.Json?["message"]?.GetValue<string>() ?? "Discord refused the connection";
                Store.Log($"discord: pipe {i} refused: {refused}");
            }
            catch (Exception e) { Store.Log($"discord: pipe {i} did not answer ({e.GetType().Name})"); }
            _pipe = null;
            pipe.Dispose();
            if (refused?.Contains("Client ID", StringComparison.OrdinalIgnoreCase) == true) break;
        }
        Status = refused != null && refused.Contains("Client ID", StringComparison.OrdinalIgnoreCase) ? "Client ID is wrong: copy it again from your Discord app"
            : refused ?? (any ? "Discord did not answer: quit Discord fully (also in the tray) and start it again" : "Discord is not running");
        return false;
    }

    /// <summary>Discord shows "Authorize" for your app; then the code becomes a token.</summary>
    private static async Task<string> Authorize(DiscordLogin login, string secret)
    {
        Status = "Allow the app in Discord…";
        Changed?.Invoke();
        Task<JsonObject> Ask(IEnumerable<string> scopes) => Request("AUTHORIZE",
            new JsonObject { ["client_id"] = login.ClientId, ["scopes"] = new JsonArray(scopes.Select(s => (JsonNode)s).ToArray()) }, TimeSpan.FromMinutes(2));
        JsonObject reply;
        try { reply = await Ask(BaseScopes.Concat(MediaScopes)); }
        catch (DiscordException e) when (e.Message.Contains("scope", StringComparison.OrdinalIgnoreCase))
        {
            // Discord does not give this app screen share and camera: everything else still works.
            Store.Log("discord: without screen share and camera: " + e.Message);
            reply = await Ask(BaseScopes);
        }
        var code = reply["data"]?["code"]?.GetValue<string>() ?? throw new DiscordException("Discord gave no login code");
        return await Token(login, secret, "authorization_code", code);
    }

    private static async Task<string> Token(DiscordLogin login, string secret, string grant, string value)
    {
        async Task<HttpResponseMessage> Post(bool withRedirect)
        {
            var form = new Dictionary<string, string>
            {
                ["client_id"] = login.ClientId, ["client_secret"] = secret, ["grant_type"] = grant,
                [grant == "refresh_token" ? "refresh_token" : "code"] = value,
            };
            if (withRedirect) form["redirect_uri"] = Redirect;
            return await Http.PostAsync(Api, new FormUrlEncodedContent(form));
        }
        var response = await Post(true);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode && grant == "authorization_code" && text.Contains("redirect", StringComparison.OrdinalIgnoreCase))
        {
            response = await Post(false);
            text = await response.Content.ReadAsStringAsync();
        }
        if (!response.IsSuccessStatusCode)
        {
            Store.Log("discord token: " + (int)response.StatusCode + " " + text);
            if (grant == "refresh_token") { login.Refresh = login.Access = ""; Save(login); return ""; }
            throw new DiscordException(text.Contains("invalid_client") ? "Client ID or Secret is wrong"
                : text.Contains("redirect") ? "Add http://localhost as a Redirect in your Discord app"
                : "Discord refused the login");
        }
        var json = JsonNode.Parse(text)!;
        var access = json["access_token"]!.GetValue<string>();
        login.Access = Protect(access);
        login.Refresh = Protect(json["refresh_token"]?.GetValue<string>() ?? "");
        if (json["scope"]?.GetValue<string>() is { } allowed) login.Scopes = allowed;
        login.Expires = DateTime.UtcNow.AddSeconds(json["expires_in"]?.GetValue<double>() ?? 3600);
        Save(login);
        return access;
    }

    public static void Disconnect(string status)
    {
        Close();
        Status = status;
        Changed?.Invoke();
    }

    private static void Close()
    {
        _ready = false;
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
        foreach (var p in Pending.Values) p.TrySetException(new IOException("Discord closed the connection"));
        Pending.Clear();
        Voice = null;
        Sharing = Camera = false; SharePid = null;
        ChannelId = ChannelName = GuildId = GuildIcon = null;
        MembersById.Clear();
        Joined.Clear();
        SpeakingIds.Clear();
    }

    // ---------- frames ----------

    private static async Task WriteFrame(int op, JsonObject body)
    {
        var pipe = _pipe ?? throw new IOException("Not connected to Discord");
        var data = Encoding.UTF8.GetBytes(body.ToJsonString());
        var frame = new byte[8 + data.Length];
        BitConverter.GetBytes(op).CopyTo(frame, 0);
        BitConverter.GetBytes(data.Length).CopyTo(frame, 4);
        data.CopyTo(frame, 8);
        await WriteLock.WaitAsync();
        try { await pipe.WriteAsync(frame); await pipe.FlushAsync(); }
        finally { WriteLock.Release(); }
    }

    private static async Task<(int Op, JsonObject? Json)> ReadFrame(Stream pipe, TimeSpan? timeout = null)
    {
        using var cts = timeout is { } t ? new CancellationTokenSource(t) : new CancellationTokenSource();
        var head = new byte[8];
        await pipe.ReadExactlyAsync(head, cts.Token);
        int op = BitConverter.ToInt32(head, 0), length = BitConverter.ToInt32(head, 4);
        if (length < 0 || length > 16 << 20) throw new IOException("Bad frame from Discord");
        var data = new byte[length];
        await pipe.ReadExactlyAsync(data, cts.Token);
        return (op, length == 0 ? null : JsonNode.Parse(data) as JsonObject);
    }

    private static async Task ReadLoop()
    {
        var pipe = _pipe;
        try
        {
            while (pipe != null && pipe == _pipe && pipe.IsConnected)
            {
                var (op, json) = await ReadFrame(pipe);
                if (op == 3) { await WriteFrame(4, json ?? new JsonObject()); continue; }
                if (op == 2) throw new IOException(json?["message"]?.GetValue<string>() ?? "Discord closed the connection");
                if (json == null) continue;
                if (json["nonce"]?.GetValue<string>() is { } nonce && Pending.TryRemove(nonce, out var waiting))
                {
                    waiting.TrySetResult(json);
                    continue;
                }
                if (json["cmd"]?.GetValue<string>() == "DISPATCH" && json["evt"]?.GetValue<string>() is { } evt)
                    _ = Task.Run(() => OnEvent(evt, json["data"] as JsonObject));
            }
        }
        catch (Exception e)
        {
            if (pipe != _pipe) return;
            Store.Log("discord: connection lost (" + e.Message + ")");
            Disconnect("Discord is not running");
        }
    }

    /// <summary>One command; throws a DiscordException with Discord's message when it refuses.</summary>
    public static async Task<JsonObject> Request(string cmd, JsonObject? args = null, TimeSpan? timeout = null, string? evt = null)
    {
        var nonce = Guid.NewGuid().ToString();
        var waiting = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending[nonce] = waiting;
        var body = new JsonObject { ["cmd"] = cmd, ["args"] = args ?? new JsonObject(), ["nonce"] = nonce };
        if (evt != null) body["evt"] = evt;
        try
        {
            await WriteFrame(1, body);
            var reply = await waiting.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(8));
            if (reply["evt"]?.GetValue<string>() == "ERROR")
                throw new DiscordException(reply["data"]?["message"]?.GetValue<string>() ?? "Discord refused " + cmd);
            return reply;
        }
        catch (TimeoutException) { throw new TimeoutException("Discord did not answer"); }
        finally { Pending.TryRemove(nonce, out _); }
    }

    private static Task Subscribe(string evt, JsonObject? args = null) => Request("SUBSCRIBE", args, evt: evt);

    private static async Task Unsubscribe(string evt, JsonObject? args = null)
    {
        try { await Request("UNSUBSCRIBE", args, evt: evt); } catch { }
    }

    // ---------- events ----------

    private static readonly string[] ChannelEvents = { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" };

    private static async Task OnEvent(string evt, JsonObject? data)
    {
        try
        {
            switch (evt)
            {
                case "VOICE_SETTINGS_UPDATE":
                    Voice = data;
                    SoundMic.Remember();
                    break;
                case "VIDEO_STATE_UPDATE":
                    Store.Log("discord: camera " + data?.ToJsonString());
                    Camera = data?["active"]?.GetValue<bool>() ?? false;
                    break;
                case "SCREENSHARE_STATE_UPDATE":
                    Store.Log("discord: screen share active: " + data?["active"]);
                    SharePid = data?["pid"]?.GetValue<int>();
                    Sharing = data?["active"]?.GetValue<bool>() ?? false;
                    break;
                case "VOICE_CHANNEL_SELECT":
                    var id = data?["channel_id"]?.GetValue<string>();
                    if (id == ChannelId) return;
                    JsonObject? channel = null;
                    if (id != null) channel = (await Request("GET_CHANNEL", new JsonObject { ["channel_id"] = id }))["data"] as JsonObject;
                    await SetChannel(channel);
                    break;
                case "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE":
                    if (data != null && ToMember(data) is { } m) { Joined.TryAdd(m.Id, ++_joins); MembersById[m.Id] = m; }
                    break;
                case "VOICE_STATE_DELETE":
                    if (data?["user"]?["id"]?.GetValue<string>() is { } gone) { MembersById.TryRemove(gone, out _); Joined.TryRemove(gone, out _); SpeakingIds.TryRemove(gone, out _); }
                    break;
                case "SPEAKING_START":
                    if (data?["user_id"]?.GetValue<string>() is { } talking) SpeakingIds[talking] = true;
                    break;
                case "SPEAKING_STOP":
                    if (data?["user_id"]?.GetValue<string>() is { } quiet) SpeakingIds.TryRemove(quiet, out _);
                    break;
                default: return;
            }
            Changed?.Invoke();
        }
        catch (Exception e) { Store.Log("discord event " + evt + ": " + e.Message); }
    }

    /// <summary>The call you are in now (or none): who is in it, and its events from now on.</summary>
    private static async Task SetChannel(JsonObject? channel)
    {
        var old = ChannelId;
        if (old != null)
            foreach (var e in ChannelEvents) await Unsubscribe(e, new JsonObject { ["channel_id"] = old });
        MembersById.Clear();
        Joined.Clear();
        SpeakingIds.Clear();
        ChannelId = channel?["id"]?.GetValue<string>();
        ChannelName = channel?["name"]?.GetValue<string>();
        var guild = channel?["guild_id"]?.GetValue<string>();
        if (guild != GuildId) GuildIcon = null;
        GuildId = guild;
        if (ChannelId == null) { Sharing = Camera = false; SharePid = null; return; }
        if (GuildId != null && GuildIcon == null)
        {
            try { GuildIcon = (await Request("GET_GUILD", new JsonObject { ["guild_id"] = GuildId }))["data"]?["icon_url"]?.GetValue<string>(); }
            catch (Exception e) { Store.Log("discord: server logo: " + e.Message); }
        }
        if (channel?["voice_states"] is JsonArray states)
            foreach (var s in states.OfType<JsonObject>())
                if (ToMember(s) is { } m) { Joined.TryAdd(m.Id, ++_joins); MembersById[m.Id] = m; }
        foreach (var e in ChannelEvents) await Subscribe(e, new JsonObject { ["channel_id"] = ChannelId });
    }

    private static DiscordMember? ToMember(JsonObject s)
    {
        var user = s["user"];
        var id = user?["id"]?.GetValue<string>();
        if (id == null) return null;
        var discordName = s["nick"]?.GetValue<string>() is { Length: > 0 } nick ? nick
            : user?["global_name"]?.GetValue<string>() ?? user?["username"]?.GetValue<string>() ?? "Someone";
        DiscordNames[id] = discordName;
        var name = Nicknames.Get(id) ?? discordName;
        var state = s["voice_state"];
        return new DiscordMember(id, name, user?["avatar"]?.GetValue<string>(),
            (int)Math.Round(s["volume"]?.GetValue<double>() ?? 100), s["mute"]?.GetValue<bool>() ?? false,
            state?["self_mute"]?.GetValue<bool>() ?? false, state?["self_deaf"]?.GetValue<bool>() ?? false);
    }

    // ---------- what the dials and keys do ----------

    /// <summary>Runs one change; reconnects once if the connection dropped. False when Discord could not do it.</summary>
    public static async Task<bool> Run(Func<Task> change)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!await EnsureAsync()) return false;
            try { await change(); return true; }
            catch (IOException) { Disconnect("Reconnecting…"); }
            catch (Exception e) { Store.Log("discord: " + e.Message); Status = e.Message; return false; }
        }
        return false;
    }

    /// <summary>Asks Discord how your microphone and sound are now.</summary>
    public static async Task ReadVoice(TimeSpan timeout)
    {
        if ((await Request("GET_VOICE_SETTINGS", timeout: timeout))["data"] is JsonObject data) { Voice = data; SoundMic.Remember(); }
    }

    public static async Task SetVoice(JsonObject args, TimeSpan? timeout = null)
    {
        var reply = await Request("SET_VOICE_SETTINGS", args, timeout);
        if (reply["data"] is JsonObject data) { Voice = data; SoundMic.Remember(); }
        Changed?.Invoke();
    }

    /// <summary>Like Discord's own mute button: while deafened it undeafens you (and your microphone comes on).</summary>
    public static Task<bool> ToggleMute() => Run(() => SetVoice(SelfDeaf
        ? new JsonObject { ["deaf"] = false, ["mute"] = false }
        : new JsonObject { ["mute"] = !SelfMute }));
    public static Task<bool> ToggleDeafen() => Run(() => SetVoice(new JsonObject { ["deaf"] = !SelfDeaf }));
    public static Task<bool> ToggleFlag(string name) => Run(() => SetVoice(new JsonObject { [name] = !Flag(name) }));

    /// <summary>Screen share or camera on or off. The first time Discord asks whether the app may do that.</summary>
    public static async Task<bool> ToggleMedia(bool camera) => await MediaReady() && await Run(() => Request(camera ? "TOGGLE_VIDEO" : "TOGGLE_SCREENSHARE"));

    private static async Task<bool> MediaReady()
    {
        if (!await EnsureAsync()) return false;
        if (ChannelId == null) { Status = "Join a call first"; return false; }
        if (!MediaAllowed && !(await EnsureAsync(interactive: true, again: true) && MediaAllowed))
        {
            Status = "Discord did not allow this";
            await EnsureAsync();
            return false;
        }
        return true;
    }

    /// <summary>The camera on or off, or sharing off; true once Discord says it is so. Never asks anything.</summary>
    public static async Task<bool> SetMedia(bool camera, bool on, TimeSpan wait)
    {
        bool Now() => camera ? Camera : Sharing;
        if (Now() == on) return true;
        await Request(camera ? "TOGGLE_VIDEO" : "TOGGLE_SCREENSHARE", timeout: wait);
        return await Until(() => Now() == on, wait);
    }

    private static async Task<bool> Until(Func<bool> done, TimeSpan wait)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Task.Delay(50))
            if (clock.Elapsed > wait) return false;
        return true;
    }

    /// <summary>Shares again what SharedSource wrote down. Null when it worked, otherwise what to tell you.</summary>
    public static async Task<string?> ShareAgain(JsonObject what, TimeSpan time, Func<Action?> showDiscord)
    {
        var confirm = TimeSpan.FromSeconds(2.5);
        if (Interlocked.Exchange(ref _choosing, 1) == 1) return "Discord is already choosing a screen";
        try
        {
            if ((string?)what["kind"] == "game")
            {
                if (SharedSource.Running(what) is not { } pid) return "The game you shared is closed";
                await Request("TOGGLE_SCREENSHARE", new JsonObject { ["pid"] = pid }, confirm);
                return await Until(() => Sharing, confirm) ? null : "Discord did not share the game again";
            }
            var title = (string?)what["kind"] == "window" ? (string?)what["title"] ?? "" : null;
            int number = 0;
            if (title == null)
            {
                if (SharedSource.Number(what) is not { } n) return "The screen you shared is off";
                number = n;
            }
            await OpenShareWindow();
            if (await Task.Run(() => ScreenPicker.Choose(number, title, time - confirm, () => Sharing, showDiscord)) is { } problem) return problem;
            if (!await Until(() => Sharing, confirm)) return "Discord did not share your screen again";
            if (SharePid == null) return null;
            // Without its own button Discord started the game that is open: better nothing than something else than before.
            await SetMedia(false, false, confirm);
            return "Share your screen again yourself: Discord chose the game";
        }
        finally { Volatile.Write(ref _choosing, 0); }
    }

    /// <summary>With Discord's own button, else through its link (which starts a game that is open at once).</summary>
    private static async Task<bool> OpenShareWindow() => await Task.Run(ScreenPicker.Open) || await Run(() => Request("TOGGLE_SCREENSHARE"));

    private static int _choosing;

    /// <summary>Shares your whole main screen, or stops sharing. Discord's link cannot name a screen, so this opens Discord's own
    /// window and chooses the screen there. Only when its button is not found, a game Discord knows starts at once instead.</summary>
    public static async Task<bool> ShareMainScreen(Func<Action?> showDiscord)
    {
        bool sharing = Sharing;
        if (Interlocked.Exchange(ref _choosing, 1) == 1) return true; // still busy with the last press
        try
        {
            if (sharing) return await ToggleMedia(false);
            if (!await MediaReady() || !await OpenShareWindow()) return false;
            var problem = await Task.Run(() => ScreenPicker.ChooseMainScreen(TimeSpan.FromSeconds(8), () => Sharing, showDiscord));
            if (problem != null) Status = problem;
            return problem == null;
        }
        catch (Exception e) { Store.Log("share: " + e.Message); Status = "Choose a screen in Discord"; return false; }
        finally { Volatile.Write(ref _choosing, 0); }
    }

    public static Task<bool> TogglePushToTalk() => Run(() =>
    {
        var mode = Voice?["mode"]?.DeepClone() as JsonObject ?? new JsonObject();
        mode["type"] = PushToTalk ? "VOICE_ACTIVITY" : "PUSH_TO_TALK";
        return SetVoice(new JsonObject { ["mode"] = mode });
    });

    public static Task<bool> SetInputVolume(int volume) =>
        Run(() => SetVoice(new JsonObject { ["input"] = new JsonObject { ["volume"] = Math.Clamp(volume, 0, 100) } }));

    public static Task<bool> SetOutputVolume(int volume) =>
        Run(() => SetVoice(new JsonObject { ["output"] = new JsonObject { ["volume"] = Math.Clamp(volume, 0, 200) } }));

    public static Task<bool> SetUserVolume(string userId, int volume) => Run(async () =>
    {
        volume = Math.Clamp(volume, 0, 200);
        await Request("SET_USER_VOICE_SETTINGS", new JsonObject { ["user_id"] = userId, ["volume"] = volume });
        if (MembersById.TryGetValue(userId, out var m)) MembersById[userId] = m with { Volume = volume };
        Changed?.Invoke();
    });

    public static Task<bool> ToggleUserMute(string userId) => Run(async () =>
    {
        bool mute = !(MembersById.GetValueOrDefault(userId)?.Muted ?? false);
        await Request("SET_USER_VOICE_SETTINGS", new JsonObject { ["user_id"] = userId, ["mute"] = mute });
        if (MembersById.TryGetValue(userId, out var m)) MembersById[userId] = m with { Muted = mute };
        Changed?.Invoke();
    });

    /// <summary>Joins a voice channel, or leaves the call (null).</summary>
    public static Task<bool> SelectVoiceChannel(string? channelId) =>
        Run(() => Request("SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = channelId, ["force"] = true, ["navigate"] = false }));

    public static Task<bool> SelectTextChannel(string channelId) =>
        Run(() => Request("SELECT_TEXT_CHANNEL", new JsonObject { ["channel_id"] = channelId }));

    /// <summary>Your servers (id, name), for choosing a channel in the settings.</summary>
    public static async Task<List<(string Id, string Name)>> Guilds()
    {
        var list = new List<(string, string)>();
        await Run(async () =>
        {
            var reply = await Request("GET_GUILDS");
            foreach (var g in reply["data"]?["guilds"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                list.Add((g["id"]!.GetValue<string>(), g["name"]?.GetValue<string>() ?? "Server"));
        });
        return list;
    }

    /// <summary>Your servers with their logos, for choosing a call on the dial while you are in none.</summary>
    public static async Task<List<(string Id, string Name, string? Icon)>?> ServerList()
    {
        var list = new List<(string, string, string?)>();
        bool ok = await Run(async () =>
        {
            var reply = await Request("GET_GUILDS");
            foreach (var g in reply["data"]?["guilds"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                list.Add((g["id"]!.GetValue<string>(), g["name"]?.GetValue<string>() ?? "Server", g["icon_url"]?.GetValue<string>()));
        });
        return ok ? list : null;
    }

    /// <summary>A server's voice channels, each with who is in it now; null when Discord could not say.</summary>
    public static async Task<List<(string Id, string Name, List<DiscordMember> People)>?> VoiceCalls(string guildId)
    {
        var list = new List<(string, string, List<DiscordMember>)>();
        bool ok = await Run(async () =>
        {
            var reply = await Request("GET_CHANNELS", new JsonObject { ["guild_id"] = guildId });
            var voice = (reply["data"]?["channels"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                .Where(c => c["type"]?.GetValue<int>() is 2 or 13)
                .Select(c => (c["id"]!.GetValue<string>(), c["name"]?.GetValue<string>() ?? "")).ToList();
            foreach (var (id, name) in voice)
            {
                var people = new List<DiscordMember>();
                try
                {
                    var channel = (await Request("GET_CHANNEL", new JsonObject { ["channel_id"] = id }))["data"];
                    foreach (var s in channel?["voice_states"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                        if (ToMember(s) is { } m) people.Add(m);
                }
                catch (DiscordException) { } // a channel you cannot see into
                list.Add((id, name, people));
            }
        });
        return ok ? list : null;
    }

    /// <summary>A server's channels: voice (type 2 and 13) and text (type 0 and 5).</summary>
    public static async Task<List<(string Id, string Name, bool Voice)>> Channels(string guildId)
    {
        var list = new List<(string, string, bool)>();
        await Run(async () =>
        {
            var reply = await Request("GET_CHANNELS", new JsonObject { ["guild_id"] = guildId });
            foreach (var c in reply["data"]?["channels"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                int type = c["type"]?.GetValue<int>() ?? -1;
                if (type is 2 or 13 or 0 or 5) list.Add((c["id"]!.GetValue<string>(), c["name"]?.GetValue<string>() ?? "", type is 2 or 13));
            }
        });
        return list;
    }
}
