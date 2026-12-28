using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>One line of a list on a dial or key: a song, playlist, album, device, …</summary>
internal sealed record ListItem(string Uri, string Name, string Sub = "", string? Image = null)
{
    /// <summary>What its cover is remembered by: songs of one album share it.</summary>
    public string CoverKey => Uri == "liked" ? "liked" : Image ?? Uri;
}

internal sealed record Device(string Id, string Name, string Type, bool Active);

/// <summary>The lists: queue, songs of a playlist or album, search results and devices, and playing from them.</summary>
internal sealed partial class SpotifyApi
{
    private string? _scope;

    /// <summary>Changing playlists needs a permission that logins from before version 2.0 do not have. Null: not known yet.</summary>
    public bool? CanEditPlaylists => _scope?.Contains("playlist-modify", StringComparison.Ordinal);

    private static ListItem? Item(JsonNode? n, string? image = null)
    {
        if ((string?)n?["uri"] is not { } uri) return null;
        var by = n["artists"] is JsonArray a ? string.Join(", ", a.Select(x => (string?)x?["name"]).Where(x => x != null))
               : (string?)n["show"]?["name"] ?? (string?)n["owner"]?["display_name"] ?? "";
        return new ListItem(uri, (string?)n["name"] ?? "", by, Image(n["album"]?["images"]) ?? Image(n["images"]) ?? Image(n["show"]?["images"]) ?? image);
    }

    private static List<ListItem> Items(JsonArray? a, Func<JsonNode?, JsonNode?>? pick = null, string? image = null) =>
        a == null ? new() : a.Select(x => Item(pick == null ? x : pick(x), image)).OfType<ListItem>().ToList();

    /// <summary>What plays and what comes next (Spotify gives up to 20 songs); null when it did not answer.</summary>
    public async Task<(ListItem? Now, List<ListItem> Next)?> Queue()
    {
        var n = await Get("/me/player/queue");
        if (n == null) return null;
        return (Item(n["currently_playing"]), Items(n["queue"] as JsonArray));
    }

    /// <summary>The first 100 songs of Liked Songs, a playlist of your own, an album or a podcast; null when Spotify does not give them.</summary>
    public async Task<List<ListItem>?> Songs(string uri)
    {
        var parts = uri.Split(':');
        string id = parts[^1], type = uri == "liked" ? "liked" : parts.Length > 1 ? parts[1] : "";
        string? path = type switch
        {
            "liked" => "/me/tracks?limit=50",
            "playlist" => $"/playlists/{id}/items?limit=50",
            "album" => $"/albums/{id}/tracks?limit=50",
            "show" => $"/shows/{id}/episodes?limit=50",
            _ => null, // Spotify no longer gives an artist's songs
        };
        if (path == null) return null;
        string? cover = type is "album" or "show" ? (await PublicInfo(uri)).Image : null;
        var list = new List<ListItem>();
        for (int offset = 0; offset < 100; offset += 50)
        {
            var n = await Get(path + "&offset=" + offset);
            if (n?["items"] is not JsonArray a) return offset == 0 ? null : list;
            list.AddRange(Items(a, x => type is "liked" or "playlist" ? x?["item"] ?? x?["track"] : x, cover));
            if (a.Count < 50) break;
        }
        return list;
    }

    public async Task<List<ListItem>?> Search(string text, string type)
    {
        var n = await Get($"/search?type={type}&limit=10&q=" + Uri.EscapeDataString(text));
        return n == null ? null : Items(n[type + "s"]?["items"] as JsonArray);
    }

    public async Task<List<Device>?> Devices()
    {
        var n = await Get("/me/player/devices");
        if (n?["devices"] is not JsonArray a) return null;
        return a.Where(d => (string?)d?["id"] != null && (bool?)d["is_restricted"] != true)
                .Select(d => new Device((string)d!["id"]!, (string?)d["name"] ?? "Device", (string?)d["type"] ?? "", (bool?)d["is_active"] ?? false)).ToList();
    }

    /// <summary>Moves the music to a device; a song that plays keeps playing, a paused one stays paused.</summary>
    public async Task<bool> Transfer(string id) =>
        await Send(HttpMethod.Put, "/me/player", new JsonObject { ["device_ids"] = new JsonArray(id) }) != null || Refused();

    private bool Refused() { Restricting |= LastStatus == 403; return false; }

    /// <summary>Spotify refused to move music to a speaker for a program: no use asking again.</summary>
    public bool Restricting { get; private set; }

    /// <summary>Music plays on one of the devices of this account, and whether that is a speaker such as Sonos.</summary>
    public async Task<(bool Playing, bool OnSpeaker)> PlaysNow()
    {
        var n = await Get("/me/player");
        if (n?["device"] != null) Restricted = (bool?)n["device"]!["is_restricted"] == true;
        return ((bool?)n?["is_playing"] == true, Restricted);
    }

    /// <summary>
    /// The song that plays, where it is, and what comes after it: for speakers that Spotify does not let other programs choose, so
    /// that they can go on with the same.
    /// </summary>
    public async Task<JsonObject?> PlayingSong()
    {
        var asked = DateTime.UtcNow;
        var (player, queue) = (Get("/me/player"), Get("/me/player/queue"));
        var n = await player;
        if ((string?)n?["item"]?["uri"] is not { } now) return null;
        var songs = new List<string> { now };
        if ((await queue)?["queue"] is JsonArray next) songs.AddRange(next.Select(x => (string?)x?["uri"]).OfType<string>().Take(20));
        return new JsonObject
        {
            ["songs"] = new JsonArray(songs.Select(s => (JsonNode?)s).ToArray()), ["ms"] = ((int?)n["progress_ms"] ?? 0) + (int)(DateTime.UtcNow - asked).TotalMilliseconds / 2,
            ["from"] = (string?)n["context"]?["uri"],
        };
    }

    public async Task<bool> PausePlaying() => await Send(HttpMethod.Put, "/me/player/pause") != null;

    /// <summary>Spotify has this device in its list now. A speaker that was quiet for a while is not in there.</summary>
    public async Task<bool> Knows(string id) => (await Devices())?.Any(d => d.Id == id) == true;

    /// <summary>Plays these songs one after the other.</summary>
    public Task<bool> PlayTracks(IEnumerable<string> uris) =>
        PlayBody(new JsonObject { ["uris"] = new JsonArray(uris.Select(u => (JsonNode?)u).ToArray()) });

    /// <summary>Plays a playlist, album or Liked Songs from this song on.</summary>
    public async Task<bool> PlayFrom(string context, string uri) =>
        await ContextUri(context) is { } c && await PlayBody(new JsonObject { ["context_uri"] = c, ["offset"] = new JsonObject { ["uri"] = uri } });

    /// <summary>The playlist or album that plays now, or null.</summary>
    public async Task<string?> PlayingContext() => (string?)(await Get("/me/player"))?["context"]?["uri"];

    /// <summary>Starts playing; when no device is active (paused for a while), on this PC.</summary>
    private async Task<bool> PlayBody(JsonObject body)
    {
        if (await Send(HttpMethod.Put, "/me/player/play", (JsonObject)body.DeepClone()) != null) return true;
        if (LastStatus != 404) return false;
        var devices = await Devices() ?? new();
        var pc = devices.FirstOrDefault(d => d.Name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
              ?? devices.FirstOrDefault(d => d.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase));
        if (pc == null) { LastStatus = 404; return false; }
        return await Send(HttpMethod.Put, "/me/player/play?device_id=" + Uri.EscapeDataString(pc.Id), body) != null;
    }

    private static string IdOf(string uri) => uri[(uri.LastIndexOf(':') + 1)..];

    /// <summary>Every song in a playlist (up to 5000), to know whether a song is in it already; null when Spotify did not answer.</summary>
    public async Task<HashSet<string>?> PlaylistUris(string playlist)
    {
        var set = new HashSet<string>();
        for (int offset = 0; offset < 5000; offset += 50)
        {
            var n = await Get($"/playlists/{IdOf(playlist)}/items?limit=50&offset={offset}&fields=items(item(uri))");
            if (n?["items"] is not JsonArray a) return null;
            foreach (var i in a) if ((string?)i?["item"]?["uri"] is { } uri) set.Add(uri);
            if (a.Count < 50) break;
        }
        return set;
    }

    public async Task<bool> AddToPlaylist(string playlist, string uri) =>
        await Send(HttpMethod.Post, $"/playlists/{IdOf(playlist)}/items", new JsonObject { ["uris"] = new JsonArray(uri) }) != null;

    public async Task<bool> RemoveFromPlaylist(string playlist, IEnumerable<string> uris) =>
        await Send(HttpMethod.Delete, $"/playlists/{IdOf(playlist)}/items",
            new JsonObject { ["items"] = new JsonArray(uris.Select(u => (JsonNode?)new JsonObject { ["uri"] = u }).ToArray()) }) != null;
}
