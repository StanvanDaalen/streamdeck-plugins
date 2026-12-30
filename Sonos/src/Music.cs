using System.Text.Json.Nodes;
using System.Security;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SonosControl;

/// <summary>One of the favorites in the Sonos app. Some only open a page there and cannot be started: <see cref="Uri"/> is empty.</summary>
internal sealed record Favorite(string Id, string Name, string Uri, string Meta);

/// <summary>Starts music on a group: a Sonos favorite or a Spotify link, through the account that is linked in the Sonos app.</summary>
internal static partial class Music
{
    public static async Task<List<Favorite>> Favorites(string host)
    {
        var xml = (await Soap.Call(host, "ContentDirectory", "Browse", 6, ("ObjectID", "FV:2"), ("BrowseFlag", "BrowseDirectChildren"), ("Filter", "*"),
            ("StartingIndex", 0), ("RequestedCount", 200), ("SortCriteria", ""))).GetValueOrDefault("Result");
        return Home.Didl(xml)?.Elements().Select(x => new Favorite((string?)x.Attribute("id") ?? "", Home.Value(x, "title"), Home.Value(x, "res"), Home.Value(x, "resMD"))).ToList() ?? [];
    }

    /// <param name="Uri">What the queue is given.</param>
    private sealed record Item(string Uri, string Id, string Class);

    [GeneratedRegex(@"(?:open\.spotify\.com/(?:intl-[\w-]+/)?|spotify:)(playlist|album|track|show|episode)[/:]([A-Za-z0-9]{10,40})")]
    private static partial Regex Link();

    public static bool IsSpotify(string text) => Link().IsMatch(text);

    private static Item? Spotify(string text)
    {
        if (Link().Match(text) is not { Success: true } m) return null;
        var id = $"spotify%3a{m.Groups[1].Value}%3a{m.Groups[2].Value}";
        return m.Groups[1].Value switch
        {
            "album" => new("x-rincon-cpcontainer:1004206c" + id, "00040000" + id, "object.container.album.musicAlbum"),
            "track" or "episode" => new(id, "00032020" + id, "object.item.audioItem.musicTrack"),
            _ => new("x-rincon-cpcontainer:1006206c" + id, "1006206c" + id, "object.container.playlistContainer"),
        };
    }

    private static string Didl(Item i, int service) =>
        "<DIDL-Lite xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\" xmlns:r=\"urn:schemas-rinconnetworks-com:metadata-1-0/\" xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\">"
        + $"<item id=\"{SecurityElement.Escape(i.Id)}\" parentID=\"-1\" restricted=\"true\"><dc:title></dc:title><upnp:class>{i.Class}</upnp:class>"
        + $"<desc id=\"cdudn\" nameSpace=\"urn:schemas-rinconnetworks-com:metadata-1-0/\">SA_RINCON{service}_X_#Svc{service}-0-Token</desc></item></DIDL-Lite>";

    private static Task<Dictionary<string, string>> Av(Room lead, string action, int seconds, params (string, object)[] args) => Soap.Call(lead.Host, "AVTransport", action, seconds, [("InstanceID", 0), .. args]);

    /// <summary>
    /// Goes on with what plays in Spotify somewhere else: the same song at the same place, then the songs that would come next.
    /// </summary>
    /// <param name="starting">Right before it starts: the other device has to be quiet then.</param>
    public static async Task Take(Room lead, List<string> songs, int ms, string? from, Func<Task> starting)
    {
        int service = await Service(lead);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        async Task<int> Add(string link)
        {
            var item = Spotify(link) ?? throw new FormatException("not a Spotify song");
            var added = await Av(lead, "AddURIToQueue", 90, ("EnqueuedURI", item.Uri), ("EnqueuedURIMetaData", Didl(item, service)), ("DesiredFirstTrackNumberEnqueued", 0), ("EnqueueAsNext", 0));
            return int.TryParse(added.GetValueOrDefault("FirstTrackNumberEnqueued"), out var f) ? f : 1;
        }
        int first = await Add(songs[0]);
        await Av(lead, "SetAVTransportURI", 10, ("CurrentURI", $"x-rincon-queue:{lead.Id}#0"), ("CurrentURIMetaData", ""));
        await Av(lead, "SetPlayMode", 5, ("NewPlayMode", "NORMAL"));
        await Av(lead, "Seek", 10, ("Unit", "TRACK_NR"), ("Target", first));
        Task To() => Av(lead, "Seek", 10, ("Unit", "REL_TIME"), ("Target", TimeSpan.FromMilliseconds(ms + clock.ElapsedMilliseconds).ToString(@"h\:mm\:ss")));
        bool there = true;
        try { await To(); } catch (Exception e) when (Soap.Expected(e)) { there = false; }
        await starting();
        await Av(lead, "Play", 15, ("Speed", 1));
        if (!there) try { await To(); } catch (Exception e) when (Soap.Expected(e)) { Log.Write("take: from the start of the song: " + e.Message); }
        // One lost connection must not cost the songs that come next: then it would be quiet after this one.
        static async Task Sure(Func<Task> step)
        {
            for (int i = 0; ; i++)
                try { await step(); return; }
                catch (Exception e) when (Soap.Expected(e) && i < 3) { await Task.Delay(400 << i); }
        }
        // The rest while it plays already.
        _ = Task.Run(async () =>
        {
            try
            {
                if (first > 1) try { await Av(lead, "RemoveTrackRangeFromQueue", 20, ("UpdateID", 0), ("StartingIndex", 1), ("NumberOfTracks", first - 1)); } catch (Exception e) when (Soap.Expected(e)) { Log.Write("take, the old queue: " + e.Message); }
                foreach (var s in songs.Skip(1).Where(IsSpotify)) await Sure(() => Add(s));
                if (from == null || !IsSpotify(from)) return;
                // A long list keeps the speaker busy for seconds, just when you turn the volume. The songs above last for more than an hour.
                await Task.Delay(Finder.Testing ? 500 : 60_000);
                string now = "";
                await Sure(async () => now = (await Av(lead, "GetPositionInfo", 5)).GetValueOrDefault("TrackURI") ?? "");
                if (songs.Any(s => now.Contains(s.Replace(":", "%3a"), StringComparison.OrdinalIgnoreCase)) || Finder.Testing) await Sure(() => Add(from));
            }
            catch (Exception e) when (Soap.Expected(e)) { Log.Write("take, what comes next: " + e.Message); }
        });
    }

    [GeneratedRegex("spotify(?:%3a|:)(track|episode)(?:%3a|:)([A-Za-z0-9]{10,40})", RegexOptions.IgnoreCase)]
    private static partial Regex Song();

    private static string? SongOf(string? uri) => Song().Match(uri ?? "") is { Success: true } m ? $"spotify:{m.Groups[1].Value.ToLowerInvariant()}:{m.Groups[2].Value}" : null;

    /// <summary>The Spotify song that plays from the queue of this speaker, where it is, and the songs after it. Empty when it is something else.</summary>
    public static async Task<JsonObject> Rest(Room lead)
    {
        var asked = System.Diagnostics.Stopwatch.StartNew();
        var at = await Av(lead, "GetPositionInfo", 5);
        if (SongOf(at.GetValueOrDefault("TrackURI")) is not { } now) return new JsonObject();
        var songs = new List<string> { now };
        if (int.TryParse(at.GetValueOrDefault("Track"), out int track) && track > 0)
            try
            {
                var xml = (await Soap.Call(lead.Host, "ContentDirectory", "Browse", 4, ("ObjectID", "Q:0"), ("BrowseFlag", "BrowseDirectChildren"), ("Filter", "*"),
                    ("StartingIndex", track), ("RequestedCount", 50), ("SortCriteria", ""))).GetValueOrDefault("Result");
                songs.AddRange(Home.Didl(xml)?.Elements().Select(x => SongOf(Home.Value(x, "res"))).OfType<string>() ?? []);
            }
            catch (Exception e) when (Soap.Expected(e)) { Log.Write("rest of the queue: " + e.Message); }
        double ms = TimeSpan.TryParse(at.GetValueOrDefault("RelTime"), out var t) ? t.TotalMilliseconds : 0;
        return new JsonObject { ["songs"] = new JsonArray(songs.Select(s => (JsonNode?)s).ToArray()), ["ms"] = (int)ms + (int)asked.ElapsedMilliseconds };
    }

    public static async Task PlaySpotify(Room lead, string link, bool shuffle)
    {
        var item = Spotify(link) ?? throw new FormatException("not a Spotify link");
        await Queue(lead, item.Uri, Didl(item, await Service(lead)), shuffle);
    }

    private static async Task<int> Service(Room lead)
    {
        // The number Sonos has for Spotify differs per region.
        int service = 2311;
        try
        {
            var list = (await Soap.Call(lead.Host, "MusicServices", "ListAvailableServices", 6)).GetValueOrDefault("AvailableServiceDescriptorList");
            if (Home.Didl(list)?.Descendants("Service").FirstOrDefault(s => (string?)s.Attribute("Name") == "Spotify")?.Attribute("Id") is { } id && int.TryParse(id.Value, out var n)) service = n * 256 + 7;
        }
        catch (Exception e) when (Soap.Expected(e)) { Log.Write("services: " + e.Message); }
        return service;
    }

    public static async Task PlayFavorite(Room lead, Favorite f, bool shuffle)
    {
        if (f.Uri.Length == 0) throw new FormatException("this favorite cannot be started");
        string[] queued = ["x-rincon-cpcontainer:", "x-rincon-playlist:", "x-sonos-spotify:", "x-sonos-http:", "x-file-cifs:", "file:"];
        if (queued.Any(q => f.Uri.StartsWith(q, StringComparison.Ordinal))) { await Queue(lead, f.Uri, f.Meta, shuffle); return; }
        await Av(lead, "SetAVTransportURI", 15, ("CurrentURI", f.Uri), ("CurrentURIMetaData", f.Meta));
        await Av(lead, "Play", 15, ("Speed", 1));
    }

    /// <summary>
    /// Behind what is in the queue, then play it, and only then take the old part away: what plays goes on until the new list is
    /// there, and nothing is lost when Sonos refuses it. A list of 2000 songs takes Sonos about 13 seconds.
    /// </summary>
    private static async Task Queue(Room lead, string uri, string meta, bool shuffle)
    {
        var added = await Av(lead, "AddURIToQueue", 90, ("EnqueuedURI", uri), ("EnqueuedURIMetaData", meta), ("DesiredFirstTrackNumberEnqueued", 0), ("EnqueueAsNext", 0));
        int first = int.TryParse(added.GetValueOrDefault("FirstTrackNumberEnqueued"), out var f) ? f : 1, count = int.TryParse(added.GetValueOrDefault("NumTracksAdded"), out var c) ? c : 1;
        if (count < 1) throw new FormatException("the list is empty");
        await Av(lead, "SetAVTransportURI", 10, ("CurrentURI", $"x-rincon-queue:{lead.Id}#0"), ("CurrentURIMetaData", ""));
        // In order while the old part goes away, so that shuffle cannot pick a song from it.
        await Av(lead, "SetPlayMode", 5, ("NewPlayMode", "NORMAL"));
        await Av(lead, "Seek", 10, ("Unit", "TRACK_NR"), ("Target", first + (shuffle ? Random.Shared.Next(count) : 0)));
        await Av(lead, "Play", 15, ("Speed", 1));
        if (first > 1) await Av(lead, "RemoveTrackRangeFromQueue", 20, ("UpdateID", 0), ("StartingIndex", 1), ("NumberOfTracks", first - 1));
        if (shuffle) await Av(lead, "SetPlayMode", 5, ("NewPlayMode", "SHUFFLE_NOREPEAT"));
    }
}
