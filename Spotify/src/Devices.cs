using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>Play on Device: the devices Spotify's servers name, those found on the home network, and opening Spotify on a TV.</summary>
internal sealed partial class Plugin
{
    private const string Here = "Playing here", OnNetwork = "On your network";
    private readonly TvRemote _tv = new();
    private List<NearDevice> _near = new();
    private DateTime _devicesUsed;
    /// <summary>The device Spotify is being opened on, and a message after a try that did not work.</summary>
    private string? _opening;
    private (string Id, string Text, DateTime Until) _deviceNote;

    /// <summary>Kept for a few minutes, but fresh when you turn the dial: a TV may have been turned on just now.</summary>
    private ListState DeviceList() => Load("devices",
        DateTime.UtcNow - _devicesUsed < TimeSpan.FromSeconds(8) ? TimeSpan.FromSeconds(30) : _media.State.Playing ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(5), AllDevices);

    private async Task<List<ListItem>?> AllDevices()
    {
        var asked = _api.Devices();
        var near = await Nearby.Find();
        var known = await asked;
        // A TV in standby may not answer; one that is connected stays in the list.
        _near = near.Concat(_tv.Known.Where(k => near.All(n => n.Id != k.Id))).ToList();
        Log.Write($"devices: Spotify names {(known == null ? "none (no answer)" : string.Join(", ", known.Select(d => $"{d.Name} ({d.Type})")))}; on the network: {string.Join(", ", near.Select(d => d.Name))}");
        if (known == null && _near.Count == 0) return null;
        // A TV with Chromecast is there twice under one name: the app on it is the one that takes the music.
        var list = (known ?? new()).GroupBy(d => d.Name).Select(g => g.OrderByDescending(d => d.Active).ThenBy(d => d.Type.StartsWith("Cast", StringComparison.OrdinalIgnoreCase)).First())
            .Select(d => new ListItem(d.Id, d.Name, d.Active ? Here : d.Type)).ToList();
        list.AddRange(_near.Where(n => list.All(d => d.Uri != n.Id && d.Name != n.Name)).Select(n => new ListItem(n.Id, n.Name, OnNetwork)));
        return list;
    }

    /// <summary>The device the dial shows by itself: one that is being opened or did not work, else the one in use.</summary>
    private int DeviceStart(List<ListItem> list) =>
        list.FindIndex(d => DeviceSub(d) != d.Sub) is >= 0 and var busy ? busy : Math.Max(0, list.FindIndex(d => d.Sub == Here));

    /// <summary>What stands under the name of a device.</summary>
    private string DeviceSub(ListItem d) =>
        _opening == d.Uri ? "Opening Spotify…" : _deviceNote.Id == d.Uri && DateTime.UtcNow < _deviceNote.Until ? _deviceNote.Text : d.Sub;

    /// <summary>Moves the music to a device; a TV that is connected is turned on and gets Spotify opened on it first.</summary>
    private async Task<bool> MoveTo(Ctx c, string id, string name)
    {
        if (_opening != null) return true; // one at a time
        // A key may remember the TV by another number (Chromecast): the name tells which one it is.
        var tv = _near.Concat(_tv.Known).FirstOrDefault(n => n.Tv && (n.Id == id || name.Length > 0 && n.Name == name));
        // A connected TV always goes through its remote: Spotify's servers still name a TV that is off, and then nothing would happen.
        if (tv == null || !_tv.Knows(tv.Id))
        {
            if (await _api.Transfer(id)) { await PlaysOn(id); return true; }
            if (_api.LastStatus is 401 or 403 or 429 or 0) return false;
            await Note(id, tv != null ? "Connect it in the settings" : "Open Spotify on it first");
            return false;
        }
        _opening = id;
        _ = Task.Run(async () =>
        {
            bool ok = false;
            try
            {
                if (await _tv.OpenSpotify(tv.Id, _near.FirstOrDefault(n => n.Id == tv.Id)?.Address))
                    // The app needs a moment before Spotify's servers know it.
                    foreach (int wait in new[] { 3, 4, 5, 8 })
                    {
                        await Task.Delay(TimeSpan.FromSeconds(wait));
                        if (ok = await _api.Transfer(tv.Id)) break;
                        if (_api.RateLimited) break;
                    }
                else ok = await _api.Transfer(id); // the remote does not answer; Spotify may still reach it
            }
            catch (Exception e) { Log.Write("tv: " + e); }
            await WithGate(async () =>
            {
                _opening = null;
                if (ok) await PlaysOn(id);
                else { await Note(id, "The TV did not take it"); await AlertAsync(c); }
                await RenderAll();
            });
        });
        await RenderAll();
        return true;
    }

    /// <summary>A key with a second device: a click is for the first one, a double-click for the second.</summary>
    private async Task PressDevice(Ctx c)
    {
        int seq = ++c.TapSeq;
        if (++c.Taps < 2)
        {
            _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
            {
                if (c.TapSeq != seq || c.Taps != 1) return;
                c.Taps = 0;
                await Sent(c, !ForThisPc(c));
                await PressItemAsync(c);
                await RenderAsync(c);
            }));
            return;
        }
        c.Taps = 0;
        string id = Str(c, "device2Id"), name = Str(c, "device2Name");
        await Sent(c, id != "here" && ForThisPc(c));
        if (id == "here") { BringHere(c); return; }
        // Spotify's servers may give a device another number than when you chose it.
        c.Second = DeviceList().Items?.FirstOrDefault(d => d.Uri == id || name.Length > 0 && d.Name == name)?.Uri ?? id;
        if (!ApiOn || !await MoveTo(c, c.Second, name)) await AlertAsync(c);
        await RenderAsync(c);
    }

    /// <summary>The key shows right away where the music goes; when it did not get there, it goes back to where it is.</summary>
    private async Task Sent(Ctx c, bool there)
    {
        (c.Going, c.GoingUntil) = (there, DateTime.UtcNow.AddSeconds(20));
        await RenderAsync(c);
        _ = Task.Delay(20200).ContinueWith(_ => WithGate(() => RenderAsync(c)));
    }

    /// <summary>The music is on the device of this key; for a key of this PC with a second device: on that one.</summary>
    private bool Away(Ctx c)
    {
        if (c.Going is { } going && DateTime.UtcNow < c.GoingUntil) return going;
        string id = Str(c, ForThisPc(c) ? "device2Id" : "deviceId"), name = Str(c, ForThisPc(c) ? "device2Name" : "deviceName");
        return ApiOn && id.Length > 0 && DeviceList().Items?.Any(d => d.Sub == Here && (d.Uri == id || name.Length > 0 && d.Name == name)) == true;
    }

    private bool OpeningSecond(Ctx c) => _opening != null && _opening == c.Second;

    private Task PlaysOn(string id)
    {
        if (_lists.TryGetValue("devices", out var state) && state.Items != null)
            state.Items = state.Items.Select(d => d with { Sub = d.Uri == id ? Here : d.Sub == Here ? "" : d.Sub }).ToList();
        return Task.CompletedTask;
    }

    private async Task Note(string id, string text)
    {
        _deviceNote = (id, text, DateTime.UtcNow.AddSeconds(5));
        await RenderAll();
    }

    // ---------- settings page ----------

    /// <summary>The TVs that can be connected, and how far that is. stage: "" or "code" (the TV shows its code).</summary>
    private async Task SendTvs(string context, string stage = "", string message = "", string id = "") => await SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = context,
        ["payload"] = new JsonObject
        {
            ["tv"] = new JsonObject
            {
                ["stage"] = stage, ["message"] = message, ["id"] = id,
                ["list"] = new JsonArray(_near.Concat(_tv.Known).Where(n => n.Tv).DistinctBy(n => n.Id)
                    .Select(n => (JsonNode)new JsonObject { ["id"] = n.Id, ["name"] = n.Name, ["connected"] = _tv.Knows(n.Id) }).ToArray()),
            },
        },
    });

    private async Task OnTvMessage(string context, JsonObject p)
    {
        string id = (string?)p["id"] ?? "";
        switch ((string?)p["cmd"])
        {
            case "tvConnect":
                if (_near.FirstOrDefault(n => n.Tv && n.Id == id) is not { } tv) { await SendTvs(context, message: "The TV does not answer. Turn it on and look again."); return; }
                try { await _tv.StartPairing(tv); await SendTvs(context, "code", id: id); }
                catch (Exception e) { Log.Write("tv: pairing: " + e.Message); await SendTvs(context, message: "The TV does not answer. Turn it on and try again."); }
                break;
            case "tvCode":
                bool ok = false;
                try { ok = await _tv.FinishPairing((string?)p["code"] ?? ""); }
                catch (Exception e) { Log.Write("tv: code: " + e.Message); }
                Log.Write(ok ? "tv: connected" : "tv: code not accepted");
                await SendTvs(context, message: ok ? "" : "That code was not right. Try again for a new one.");
                break;
            case "tvForget":
                _tv.Forget(id);
                await SendTvs(context);
                break;
        }
    }
}
