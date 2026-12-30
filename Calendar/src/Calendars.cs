using System.Net;
using System.Text.Json.Nodes;

namespace StanCalendar;

internal sealed class Cal
{
    public required string Id { get; init; }
    public string Name = "", Color = "";
    public string? Text, Tag, Error;
    public DateTime LastOk = DateTime.MinValue, LastRead = DateTime.MinValue;
    public List<Item> Items = new();
}

/// <summary>Downloads the calendars every five minutes, and keeps what it knew when there is no internet.</summary>
internal sealed class Calendars
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5), Retry = TimeSpan.FromSeconds(30), Old = TimeSpan.FromHours(1);
    private static readonly string[] Palette = { "#5B8DEF", "#B07BE8", "#2FB8A6", "#E873A8", "#D9B23C", "#7FA7C9" };
    private readonly HttpClient _http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 30_000_000 };
    private readonly SemaphoreSlim _busy = new(1, 1);
    private volatile IReadOnlyList<Cal> _cals = Array.Empty<Cal>();
    private volatile IReadOnlyList<Item> _items = Array.Empty<Item>();
    private DateTime _next = DateTime.MinValue;

    public IReadOnlyList<Cal> All => _cals;
    public IReadOnlyList<Item> Items => _items;
    public string Opens { get; private set; } = "google";
    /// <summary>Goes up when there is something new to draw.</summary>
    public int Version { get; private set; }

    public Calendars()
    {
        var data = Store.Load();
        Opens = (string?)data["opens"] == "outlook" ? "outlook" : "google";
        _cals = (data["calendars"] as JsonArray ?? new()).OfType<JsonObject>().Where(o => o["id"] != null)
            .Select(o => new Cal { Id = (string)o["id"]!, Name = (string?)o["name"] ?? "Calendar", Color = Hex((string?)o["color"]) ?? Palette[0] }).ToList();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("StreamDeckCalendar/1.0");
    }

    private static string? Hex(string? c) => c != null && System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$") ? c : null;

    private void Save() => Store.Save(new JsonObject
    {
        ["opens"] = Opens,
        ["calendars"] = new JsonArray(_cals.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["color"] = c.Color }).ToArray()),
    });

    public Cal? Find(string id) => _cals.FirstOrDefault(c => c.Id == id);

    /// <summary>True when nothing came in for over an hour: what the key shows may have changed since.</summary>
    public bool Stale(HashSet<string>? only) => _cals.Any(c => (only == null || only.Contains(c.Id)) && c.LastOk != DateTime.MinValue && DateTime.UtcNow - c.LastOk > Old);

    public bool Due => _cals.Count > 0 && DateTime.UtcNow >= _next;

    public async Task RefreshAsync()
    {
        if (!await _busy.WaitAsync(0)) return;
        try
        {
            var cals = _cals;
            await Task.WhenAll(cals.Select(LoadAsync));
            _next = DateTime.UtcNow + (cals.Any(c => c.Error != null) ? Retry : Every);
            // Not working for a long time (a link that was withdrawn): no need to ask twice a minute.
            if (cals.Any(c => c.Error != null) && cals.All(c => c.Error == null || DateTime.UtcNow - c.LastOk > Old)) _next = DateTime.UtcNow + (cals.Any(c => c.LastOk == DateTime.MinValue && c.Error == Offline) ? Retry : Every);
            Rebuild();
        }
        finally { _busy.Release(); }
    }

    public const string Offline = "No connection";

    private async Task LoadAsync(Cal c)
    {
        try
        {
            var link = Store.GetLink(c.Id);
            if (link == null) { c.Error = "Link missing, add it again"; return; }
            var (text, tag, error) = await GetAsync(link, c.Text == null ? null : c.Tag);
            c.Error = error;
            if (error == null) c.LastOk = DateTime.UtcNow;
            bool changed = text != null && text != c.Text;
            if (text != null) (c.Text, c.Tag) = (text, tag);
            // Read again every hour as well: the two weeks move along with the day.
            if (c.Text != null && (changed || DateTime.UtcNow - c.LastRead > Old)) { c.Items = Feed.Read(c.Id, c.Text, DateTime.UtcNow, Log.Write); c.LastRead = DateTime.UtcNow; }
        }
        catch (Exception e) { c.Error = "Could not be read"; Log.Write("calendar: " + e.GetType().Name); }
    }

    /// <summary>Never logs or returns the link itself.</summary>
    private async Task<(string? Text, string? Tag, string? Error)> GetAsync(string link, string? tag)
    {
        try
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, link);
            if (tag != null) ask.Headers.TryAddWithoutValidation("If-None-Match", tag);
            using var r = await _http.SendAsync(ask);
            if (r.StatusCode == HttpStatusCode.NotModified) return (null, tag, null);
            if (!r.IsSuccessStatusCode) { Log.Write("calendar answered " + (int)r.StatusCode); return (null, null, (int)r.StatusCode is 401 or 403 or 404 or 410 ? "Link does not work (any more)" : "No answer (" + (int)r.StatusCode + ")"); }
            var text = System.Text.Encoding.UTF8.GetString(await r.Content.ReadAsByteArrayAsync()).TrimStart('\uFEFF');
            if (!text.TrimStart().StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) return (null, null, "This is not an iCal link");
            return (text, r.Headers.ETag?.ToString(), null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { Log.Write("calendar: " + e.GetType().Name); return (null, null, Offline); }
    }

    private void Rebuild()
    {
        // The same appointment in two calendars (work also added to Google) counts once.
        _items = _cals.SelectMany(c => c.Items).DistinctBy(i => (i.Title, i.Start, i.End)).OrderBy(i => i.Start).ThenBy(i => i.End).ToList();
        Version++;
    }

    /// <summary>Adds a calendar once its link works. Returns what is wrong, or null.</summary>
    public async Task<string?> AddAsync(string? pasted)
    {
        if (Feed.Clean(pasted) is not { } link) return "This is not a link. Copy the whole address, it starts with https.";
        await _busy.WaitAsync();
        try
        {
            if (_cals.Any(c => Store.GetLink(c.Id) == link)) return "This calendar is already here.";
            var (text, tag, error) = await GetAsync(link, null);
            if (text == null) return error == "This is not an iCal link" ? "This link opens a web page. Copy the iCal (ICS) address instead." : error + ".";
            var c = new Cal { Id = Guid.NewGuid().ToString("N")[..8], Name = Feed.Name(text) ?? "Calendar", Color = Palette.FirstOrDefault(p => _cals.All(x => x.Color != p)) ?? Palette[0], Text = text, Tag = tag };
            c.Items = Feed.Read(c.Id, text, DateTime.UtcNow, Log.Write);
            c.LastOk = c.LastRead = DateTime.UtcNow;
            Store.SetLink(c.Id, link);
            _cals = _cals.Append(c).ToList();
            Save();
            Rebuild();
            return null;
        }
        catch (Exception e) { Log.Write("add: " + e.GetType().Name); return "This calendar could not be read."; }
        finally { _busy.Release(); }
    }

    public async Task RemoveAsync(string id)
    {
        await _busy.WaitAsync();
        try
        {
            if (Find(id) == null) return;
            Store.RemoveLink(id);
            _cals = _cals.Where(c => c.Id != id).ToList();
            Save();
            Rebuild();
        }
        finally { _busy.Release(); }
    }

    public void Change(string id, string? name, string? color)
    {
        if (Find(id) is not { } c) return;
        if (name?.Trim() is { Length: > 0 } n) c.Name = n.Length > 40 ? n[..40] : n;
        if (Hex(color) is { } h) c.Color = h;
        Save();
        Version++;
    }

    public void SetOpens(string? where) { Opens = where == "outlook" ? "outlook" : "google"; Save(); }
}
