using System.Xml.Linq;

namespace SonosControl;

/// <param name="Host">address:port</param>
/// <param name="Tv">A soundbar: it has the TV, and its Sub and surrounds belong to it.</param>
/// <param name="Sub">With a Sub.</param>
internal sealed record Room(string Id, string Name, string Host, bool Tv, bool Sub = false);

/// <summary>Rooms that play together. The lead has the music; the others follow it.</summary>
internal sealed record Group(Room Lead, List<Room> Rooms)
{
    public bool Is(IEnumerable<string> ids) => Rooms.Select(r => r.Id).ToHashSet().SetEquals(ids);
}

internal sealed record Level(int Volume, bool Muted);

/// <summary>What a group plays.</summary>
/// <param name="Part">How far the song is, 0 to 1; null when that is not known (radio, TV).</param>
internal sealed record Playing(string State, string Uri, int Tracks, string Title, string Artist, string? Cover, double? Part = null)
{
    public static readonly Playing Nothing = new("STOPPED", "", 0, "", "", null);
    public bool Now => State is "PLAYING" or "TRANSITIONING";
    /// <summary>Spotify itself plays here and stays in control, unlike a queue of the speakers with Spotify songs.</summary>
    public bool Connect => IsConnect(Uri);
    public static bool IsConnect(string uri) => uri.StartsWith("x-sonos-vli:", StringComparison.Ordinal) && uri.Contains("spotify", StringComparison.Ordinal);
    public bool OnTv => Uri.StartsWith("x-sonos-htastream:", StringComparison.Ordinal);
}

/// <summary>Everything the plugin knows at one moment; never changed, only replaced.</summary>
internal sealed record Snapshot(List<Group> Groups, Dictionary<string, Playing> Plays, Dictionary<string, Level> GroupLevels, Dictionary<string, Level> RoomLevels)
{
    public static readonly Snapshot Empty = new([], new(), new(), new());
    public IEnumerable<Room> Rooms => Groups.SelectMany(g => g.Rooms);
    public Group? GroupOf(string? room) => Groups.FirstOrDefault(g => g.Rooms.Any(r => r.Id == room));
    public Playing PlayOf(Group g) => Plays.GetValueOrDefault(g.Lead.Id) ?? Playing.Nothing;
}

/// <summary>The speakers in the house: reads what they do and groups them. A soundbar with its Sub and surrounds is one room and stays whole.</summary>
internal sealed class Home
{
    private List<string> _hosts = Finder.Saved();
    private DateTime _searched = DateTime.MinValue;
    private readonly SemaphoreSlim _refresh = new(1, 1);

    public Snapshot Now { get; private set; } = Snapshot.Empty;
    public bool Online { get; private set; }

    private static Task<Dictionary<string, string>> Av(Room r, string action, params (string, object)[] args) => Soap.Call(r.Host, "AVTransport", action, 5, [("InstanceID", 0), .. args]);
    private static Task<Dictionary<string, string>> Render(Room r, string action, params (string, object)[] args) => Soap.Call(r.Host, "RenderingControl", action, 4, [("InstanceID", 0), ("Channel", "Master"), .. args]);
    private static Task<Dictionary<string, string>> GroupRender(Room r, string action, params (string, object)[] args) => Soap.Call(r.Host, "GroupRenderingControl", action, 4, [("InstanceID", 0), .. args]);

    // ---------- reading ----------

    /// <summary>Which rooms there are and how they are grouped. Any speaker knows; the ones known are asked before searching.</summary>
    public async Task<List<Group>?> ReadGroups(bool search = false)
    {
        if (!search)
            foreach (var host in _hosts.ToList())
                if (await GroupsFrom(host) is { } groups) return groups;
        if (!search && DateTime.UtcNow - _searched < TimeSpan.FromSeconds(20)) return null;
        _searched = DateTime.UtcNow;
        foreach (var host in await Finder.Search())
            if (await GroupsFrom(host) is { } groups) return groups;
        return null;
    }

    private async Task<List<Group>?> GroupsFrom(string host)
    {
        try
        {
            var xml = (await Soap.Call(host, "ZoneGroupTopology", "GetZoneGroupState", 3)).GetValueOrDefault("ZoneGroupState") ?? "";
            var groups = new List<Group>();
            foreach (var g in XDocument.Parse(xml).Descendants("ZoneGroup"))
            {
                // Sub, surrounds and the second speaker of a stereo pair are not rooms: they are never touched by themselves.
                var rooms = g.Elements("ZoneGroupMember").Where(m => (string?)m.Attribute("Invisible") != "1" && (string?)m.Attribute("IsZoneBridge") != "1").Select(m =>
                {
                    var at = Uri.TryCreate((string?)m.Attribute("Location"), UriKind.Absolute, out var u) ? $"{u.Host}:{u.Port}" : "";
                    return new Room((string?)m.Attribute("UUID") ?? "", (string?)m.Attribute("ZoneName") ?? "?", at, m.Attribute("HTSatChanMapSet") != null || m.Elements("Satellite").Any(),
                        $"{(string?)m.Attribute("HTSatChanMapSet")};{(string?)m.Attribute("ChannelMapSet")}".Contains(":SW"));
                }).Where(r => r.Id.Length > 0 && Finder.Local(r.Host)).ToList();
                if (rooms.Count == 0) continue;
                groups.Add(new Group(rooms.FirstOrDefault(r => r.Id == (string?)g.Attribute("Coordinator")) ?? rooms[0], rooms));
            }
            if (groups.Count == 0) return null;
            groups.Sort((a, b) => string.CompareOrdinal(a.Lead.Name, b.Lead.Name));
            var hosts = groups.SelectMany(g => g.Rooms).Select(r => r.Host).Order().ToList();
            if (!hosts.SequenceEqual(_hosts)) { _hosts = hosts; Finder.Save(hosts); }
            return groups;
        }
        catch (Exception e) when (Soap.Expected(e)) { return null; }
    }

    /// <summary>An address typed in the settings, for a network where searching does not work.</summary>
    public async Task<bool> Try(string address)
    {
        var host = address.Contains(':') ? address : address + ":1400";
        return Finder.Local(host) && await GroupsFrom(host) != null;
    }

    public async Task Refresh(bool levels, bool search = false)
    {
        await _refresh.WaitAsync();
        try
        {
            if (await ReadGroups(search) is not { } groups) { Online = false; return; }
            var plays = new Dictionary<string, Playing>();
            var groupLevels = new Dictionary<string, Level>();
            var roomLevels = new Dictionary<string, Level>();
            await Task.WhenAll(groups.Select(async g =>
            {
                var play = await ReadPlay(g.Lead) ?? Now.Plays.GetValueOrDefault(g.Lead.Id) ?? Playing.Nothing; // no answer once: as it was
                var level = levels ? await ReadLevel(() => GroupRender(g.Lead, "GetGroupVolume"), () => GroupRender(g.Lead, "GetGroupMute")) ?? Now.GroupLevels.GetValueOrDefault(g.Lead.Id) : null;
                lock (plays) { plays[g.Lead.Id] = play; if (level != null) groupLevels[g.Lead.Id] = level; }
            }).Concat(groups.SelectMany(g => g.Rooms).Select(async r =>
            {
                if (!levels) return;
                var level = await ReadLevel(() => Render(r, "GetVolume"), () => Render(r, "GetMute")) ?? Now.RoomLevels.GetValueOrDefault(r.Id);
                if (level != null) lock (roomLevels) roomLevels[r.Id] = level;
            })));
            Now = new Snapshot(groups, plays, groupLevels, roomLevels);
            Online = true;
        }
        finally { _refresh.Release(); }
    }

    private static async Task<Level?> ReadLevel(Func<Task<Dictionary<string, string>>> volume, Func<Task<Dictionary<string, string>>> mute)
    {
        try { return new Level(int.TryParse((await volume()).GetValueOrDefault("CurrentVolume"), out var v) ? Math.Clamp(v, 0, 100) : 0, (await mute()).GetValueOrDefault("CurrentMute") == "1"); }
        // 701 or 800: it just joined another group, the next look has the right one.
        catch (Exception e) when (Soap.Expected(e)) { if (e is not SonosException { Code: 701 or 800 }) Log.Write("volume: " + e.Message); return null; }
    }

    private static async Task<Playing?> ReadPlay(Room lead)
    {
        try
        {
            var state = (await Av(lead, "GetTransportInfo")).GetValueOrDefault("CurrentTransportState") ?? "STOPPED";
            var media = await Av(lead, "GetMediaInfo");
            var at = await Av(lead, "GetPositionInfo");
            string title = "", artist = "", cover = "";
            if (Didl(at.GetValueOrDefault("TrackMetaData")) is { } track)
            {
                title = Value(track, "title"); artist = Value(track, "creator"); cover = Value(track, "albumArtURI");
                // Radio: the song is in streamContent; the title of the track is often only a file name.
                if (Value(track, "streamContent") is { Length: > 0 } stream) { title = stream; artist = ""; }
            }
            if (Didl(media.GetValueOrDefault("CurrentURIMetaData")) is { } source && Value(source, "title") is { Length: > 0 } station)
            {
                if (title.Length == 0 || title.Contains("://") || title.StartsWith("x-", StringComparison.Ordinal)) title = station;
                else if (artist.Length == 0 && station != title) artist = station;
            }
            var url = cover.Length == 0 ? null : cover.StartsWith('/') ? $"http://{lead.Host}{cover}" : cover.StartsWith("https://", StringComparison.Ordinal) || cover.StartsWith($"http://{lead.Host}/", StringComparison.Ordinal) ? cover : null;
            return new Playing(state, media.GetValueOrDefault("CurrentURI") ?? "", int.TryParse(media.GetValueOrDefault("NrTracks"), out var n) ? n : 0, title, artist, url, PartOf(at));
        }
        catch (Exception e) when (Soap.Expected(e)) { Log.Write($"{lead.Name}: {e.Message}"); return null; }
    }

    private static double? PartOf(Dictionary<string, string> at) =>
        TimeSpan.TryParse(at.GetValueOrDefault("RelTime"), out var now) && TimeSpan.TryParse(at.GetValueOrDefault("TrackDuration"), out var all) && all > TimeSpan.Zero ? Math.Clamp(now / all, 0, 1) : null;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _models = new();

    /// <summary>"Arc + Sub" or "One SL"; empty until the speaker told it.</summary>
    public string Model(Room r)
    {
        if (_models.TryAdd(r.Id, ""))
            _ = Task.Run(async () =>
            {
                try
                {
                    var xml = await Soap.Picture($"http://{r.Host}/xml/device_description.xml");
                    if (Didl(xml == null ? null : System.Text.Encoding.UTF8.GetString(xml)) is { } d && Value(d, "displayName") is { Length: > 0 } name) { _models[r.Id] = name; return; }
                }
                catch (Exception e) when (Soap.Expected(e)) { Log.Write("model: " + e.Message); }
                await Task.Delay(30000);
                _models.TryRemove(r.Id, out _); // asked again later
            });
        return _models.GetValueOrDefault(r.Id) is { Length: > 0 } model ? model + (r.Sub ? " + Sub" : "") : "";
    }

    internal static XElement? Didl(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml[0] != '<') return null;
        try { return XDocument.Parse(xml).Root; } catch (System.Xml.XmlException) { return null; }
    }

    internal static string Value(XElement x, string name) => x.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

    // ---------- volume and playing ----------

    public static Task SetVolume(Room r, int volume) => Render(r, "SetVolume", ("DesiredVolume", Math.Clamp(volume, 0, 100)));
    public static Task SetMute(Room r, bool on) => Render(r, "SetMute", ("DesiredMute", on ? 1 : 0));
    /// <summary>The group's volume keeps the difference between the rooms as it was at the snapshot.</summary>
    public static Task KeepBalance(Room lead) => GroupRender(lead, "SnapshotGroupVolume");
    public static Task SetGroupVolume(Room lead, int volume) => GroupRender(lead, "SetGroupVolume", ("DesiredVolume", Math.Clamp(volume, 0, 100)));
    public static Task SetGroupMute(Room lead, bool on) => GroupRender(lead, "SetGroupMute", ("DesiredMute", on ? 1 : 0));

    public static async Task<bool> Plays(Room lead)
    {
        try { return (await Av(lead, "GetTransportInfo")).GetValueOrDefault("CurrentTransportState") == "PLAYING"; }
        catch (Exception e) when (Soap.Expected(e)) { return false; }
    }
    /// <summary>Spotify itself plays here now, asked to the speaker.</summary>
    public static async Task<bool> OnConnect(Room lead)
    {
        try { return Playing.IsConnect((await Av(lead, "GetMediaInfo")).GetValueOrDefault("CurrentURI") ?? "") && await Plays(lead); }
        catch (Exception e) when (Soap.Expected(e)) { return false; }
    }
    /// <summary>Lets this speaker fetch what your Spotify plays on another device.</summary>
    public static async Task Fetch(Room lead)
    {
        await Av(lead, "SetAVTransportURI", ("CurrentURI", $"x-sonos-vli:{lead.Id}:2,spotify"), ("CurrentURIMetaData", ""));
        await Play(lead);
    }
    public static Task Play(Room lead) => Av(lead, "Play", ("Speed", 1));
    public static Task Skip(Room lead, bool next) => Av(lead, next ? "Next" : "Previous");
    public static async Task Pause(Room lead)
    {
        try { await Av(lead, "Pause"); }
        catch (SonosException) { await Av(lead, "Stop"); } // some radio stations can only stop
    }

    // ---------- grouping ----------

    /// <summary>
    /// An order the speaker may carry out while its answer gets lost or comes late: no reason to give up. What the speakers say
    /// about their groups afterwards tells whether it worked.
    /// </summary>
    private static async Task Try(string what, Func<Task> order)
    {
        try { await order(); }
        catch (Exception e) when (Soap.Expected(e)) { Log.Write($"{what}: {e.Message}; looking whether it worked"); }
    }

    private static Task Leave(Room r) => Av(r, "BecomeCoordinatorOfStandaloneGroup");
    private static Task Join(Room r, Room lead) => Av(r, "SetAVTransportURI", ("CurrentURI", "x-rincon:" + lead.Id), ("CurrentURIMetaData", ""));

    /// <summary>One room more in the group of <paramref name="lead"/>: it gets what plays there. Rooms it had with it stay behind with their music.</summary>
    public async Task Add(Room r, Room lead)
    {
        if (Now.GroupOf(r.Id) is { } from && from.Lead.Id == r.Id && from.Rooms.Count > 1) await Leave(r);
        await Join(r, lead);
    }

    /// <summary>One room out of its group. When it had the music, Sonos hands that to the rooms that stay.</summary>
    public Task Drop(Room r) => Leave(r);

    /// <summary>Every room by itself. The room with the music keeps playing.</summary>
    public async Task Separate(Group g)
    {
        for (int i = 0; ; i++)
        {
            await Task.WhenAll(g.Rooms.Where(r => r.Id != g.Lead.Id).Select(r => Try("leave", () => Leave(r))));
            for (int k = 0; k < 8; k++)
            {
                if ((await ReadGroups())?.FirstOrDefault(x => x.Rooms.Any(r => r.Id == g.Lead.Id)) is not { } now) { await Task.Delay(300); continue; }
                if (now.Rooms.Count == 1) return;
                g = now;
                await Task.Delay(300);
            }
            if (i == 2) throw new HttpRequestException("separating did not work");
        }
    }

    /// <summary>
    /// Puts exactly these rooms together and returns the lead. What plays in one of them goes on, now in all of them.
    /// Other rooms are left alone, unless they were grouped with these: then they get loose.
    /// </summary>
    /// <param name="fresh">Something new is started after this, so what plays now does not matter.</param>
    public async Task<Room> Together(HashSet<string> ids, Dictionary<string, int> volumes, bool fresh)
    {
        var groups = await ReadGroups() ?? throw new HttpRequestException("no speakers found");
        var rooms = groups.SelectMany(g => g.Rooms).Where(r => ids.Contains(r.Id)).ToList();
        if (rooms.Count == 0) throw new HttpRequestException("none of the rooms found");

        // Volumes first: nothing gets loud for a moment.
        await SetVolumes(rooms, volumes);

        var lead = await PickLead(groups, ids, rooms, fresh);
        var until = DateTime.UtcNow.AddSeconds(20);
        var lost = DateTime.UtcNow.AddSeconds(20);
        for (int attempt = 0; ; attempt++)
        {
            groups = await ReadGroups() ?? throw new HttpRequestException("no speakers found");
            if (groups.FirstOrDefault(g => g.Rooms.Any(r => r.Id == lead.Id)) is not { } mine)
            {
                if (DateTime.UtcNow > lost) throw new HttpRequestException($"{lead.Name} is gone");
                await Task.Delay(400);
                continue;
            }
            if (mine.Lead.Id == lead.Id && mine.Is(rooms.Select(r => r.Id))) return lead;
            if (DateTime.UtcNow > until) throw new HttpRequestException("grouping did not work");
            if (attempt > 0) await Task.Delay(300); // the speakers need a moment to tell each other
            if (attempt % 4 != 0) continue;
            if (attempt > 0) Log.Write("grouping: once more");

            if (mine.Lead.Id != lead.Id) await Try("leave", () => Leave(lead));
            else foreach (var r in mine.Rooms.Where(r => !ids.Contains(r.Id))) await Try("leave", () => Leave(r));
            await Task.WhenAll(rooms.Where(r => r.Id != lead.Id).Select(async r =>
            {
                if (groups.FirstOrDefault(g => g.Rooms.Any(x => x.Id == r.Id)) is not { } from || from.Lead.Id == lead.Id) return;
                // It leads a group with rooms that stay behind: hand the music over to those first.
                if (from.Lead.Id == r.Id && from.Rooms.Any(x => !ids.Contains(x.Id))) await Try("leave", () => Leave(r));
                await Try("join", () => Join(r, lead));
            }));
        }
    }

    /// <summary>Each room its own volume; a volume above 0 also ends its mute.</summary>
    public static Task SetVolumes(IEnumerable<Room> rooms, Dictionary<string, int> volumes) => Task.WhenAll(rooms.Where(r => volumes.ContainsKey(r.Id)).Select(async r =>
    {
        // Setting it twice does no harm, so a lost answer is asked again.
        for (int i = 0; ; i++)
            try { await SetVolume(r, volumes[r.Id]); if (volumes[r.Id] > 0) await SetMute(r, false); return; }
            catch (Exception e) when (i == 0 && Soap.Expected(e)) { Log.Write($"volume of {r.Name}: {e.Message}; once more"); }
    }));

    private async Task<Room> PickLead(List<Group> groups, HashSet<string> ids, List<Room> rooms, bool fresh)
    {
        if (!fresh)
        {
            var plays = new List<(Group Group, Playing Play)>();
            foreach (var g in groups.Where(g => g.Rooms.Any(r => ids.Contains(r.Id)))) plays.Add((g, await ReadPlay(g.Lead) ?? Now.PlayOf(g)));
            var source = plays.Where(p => p.Play.Now && p.Play.Connect).Concat(plays.Where(p => p.Play.Now)).Concat(plays.Where(p => p.Play.State == "PAUSED_PLAYBACK")).Concat(plays.Where(p => p.Play.Uri.Length > 0))
                .Select(p => p.Group).FirstOrDefault();
            if (source != null)
            {
                if (ids.Contains(source.Lead.Id)) return source.Lead;
                // The room with the music is not one of these: it leaves, and Sonos hands the music to a room that stays.
                await Try("leave", () => Leave(source.Lead));
                for (int i = 0; i < 6; i++)
                {
                    await Task.Delay(300);
                    var now = (await ReadGroups())?.FirstOrDefault(g => g.Lead.Id != source.Lead.Id && g.Rooms.Any(r => ids.Contains(r.Id) && source.Rooms.Any(s => s.Id == r.Id)));
                    if (now == null) continue;
                    if (ids.Contains(now.Lead.Id)) return now.Lead;
                    await Try("leave", () => Leave(now.Lead));
                }
            }
        }
        // Not the soundbar when there is a choice: it leaves the group by itself when the TV goes on, and would take the music along.
        return groups.Where(g => g.Rooms.All(r => ids.Contains(r.Id)) && !g.Lead.Tv).OrderByDescending(g => g.Rooms.Count).FirstOrDefault()?.Lead
            ?? rooms.FirstOrDefault(r => !r.Tv) ?? rooms[0];
    }
}
