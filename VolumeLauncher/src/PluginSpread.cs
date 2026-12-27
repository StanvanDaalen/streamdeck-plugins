using System.Text.Json.Nodes;
using StanDialCover;

namespace GameVolume;

/// <summary>
/// Opening up: your series, or your series and apps, over all dials of the Stream Deck without going to another page. Opened
/// with a tap on Continue Watching or App Volume. The last dial goes back, and turns through the rest. The dials of the
/// other plugins are borrowed (DialCover.cs). Everything here runs inside the gate.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>What one dial shows and opens. Art gets the line to show instead of its own, and whether it is the chosen one.</summary>
    private sealed record SpreadItem(string Id, Func<string?, bool, string> Art, Action<Func<bool, Task>> Open, bool Vpn, Func<bool> Playing);

    private sealed class Spread
    {
        public required Cover Cover;
        public required string Device, Kind;
        public List<string> Dials = new();
        public List<SpreadItem> Items = new();
        public int First;
        public string? Chosen, Say;
        public readonly Dictionary<string, string> Drawn = new();
        public int Room => Dials.Count - 1;
        public int Last => Math.Max(0, Items.Count - Room);
    }

    private static readonly TimeSpan SpreadStays = TimeSpan.FromSeconds(SettingsStore.Testing ? 4 : 15);
    private Spread? _spread;
    private readonly CoverHost _cover;
    private readonly Dictionary<string, string> _devices = new();

    private async Task OpenSpread(string dial, string kind)
    {
        var device = _devices.GetValueOrDefault(dial) is { Length: > 0 } known ? known : _devices.Values.FirstOrDefault(d => d.Length > 0) ?? "";
        CloseSpread();
        var cover = await Cover.Open(device, SettingsStore.Log, SpreadStays);
        if (cover.Dials.Count < 2) { cover.Dispose(); SettingsStore.Log("open up: no other dials"); return; }
        var s = _spread = new Spread { Cover = cover, Device = device, Kind = kind, Dials = cover.Dials.Select(d => d.Context).ToList() };
        s.Items = kind == "apps" && _contexts.GetValueOrDefault(dial) is { } c ? SpreadApps(c) : SpreadSeries().ToList();
        cover.Event += (id, m) => WithGate(() => OnSpread(s, id, m));
        cover.Start(cover.Dials);
        RenderSpread();
    }

    private void CloseSpread()
    {
        _spread?.Cover.Dispose();
        _spread = null;
    }

    private IEnumerable<SpreadItem> SpreadSeries()
    {
        LookAtVideos();
        foreach (var w in WatchHistory.ListWithTrackers("", false).DistinctBy(SeriesId))
        {
            var id = SeriesId(w);
            Watched Now() => _open.FirstOrDefault(o => SeriesId(o.Item) == id).Item ?? w;
            yield return new SpreadItem(id, (say, chosen) =>
            {
                var (now, video) = (Now(), VideoOf(w));
                var service = WatchKeys.ServiceOf(now);
                return SeriesArt.SeriesDial(now.Series.Length > 0 ? now.Series : now.Title, service?.Id, SeriesArt.ColorsOf(now.Series, now.Art, service?.Color),
                    say ?? SeriesLine(now, video), DonePart(now, video), chosen || video is { Playing: true });
            }, done => OpenSeries(Now(), "", done), WatchKeys.ServiceOf(w) is { } s && WatchKeys.NeedsVpn(s.Id), () => VideoOf(w) is { Playing: true });
        }
    }

    /// <summary>The series you watched last, then the apps of this dial.</summary>
    private List<SpreadItem> SpreadApps(Ctx c)
    {
        var browser = Str(c, "app", "") is var own && StreamingServices.IsBrowser(own) ? own : SeriesBrowser();
        return SpreadSeries().Take(1).Concat(TilesOf(c).Where(t => t.Id != SeriesTile).Select(t =>
        {
            bool vpn = WatchKeys.NeedsVpn(t.Id);
            var country = G.ServiceVpn.GetValueOrDefault(t.Id);
            return new SpreadItem("app:" + t.Id, (say, chosen) => SeriesArt.AppDial(t, say ?? (vpn ? "via " + (country == "US" ? "USA" : country) : ""), chosen),
                done => OpenApp(t, browser, "", done), vpn, () => false);
        })).ToList();
    }

    private async Task OnSpread(Spread s, string id, JsonObject m)
    {
        if (_spread != s) return;
        int dial = s.Dials.IndexOf(id);
        switch ((string?)m["event"])
        {
            case "idle" when s.Chosen == null:
            case "gone": CloseSpread(); break; // another page, or another plugin has the dials
            case "dialRotate" when dial == s.Room:
                s.First = Math.Clamp(s.First + ((int?)m["ticks"] ?? 0), 0, s.Last);
                RenderSpread();
                break;
            case "dialDown" or "touchTap" when dial == s.Room: CloseSpread(); break;
            case "dialDown" or "touchTap" when dial >= 0 && s.Chosen == null && s.Items.ElementAtOrDefault(s.First + dial) is { } item:
                (s.Chosen, s.Say) = (item.Id, item.Vpn ? "VPN first\u2026" : "Opening\u2026");
                RenderSpread();
                item.Open(async opened =>
                {
                    if (_spread != s) return;
                    s.Say = opened ? null : "Did not work";
                    RenderSpread();
                    // Long enough to see what happened.
                    _ = Task.Delay(opened ? 900 : 2500).ContinueWith(_ => WithGate(() => { if (_spread == s) CloseSpread(); return Task.CompletedTask; }));
                    await Task.CompletedTask;
                });
                break;
        }
        await Task.CompletedTask;
    }

    private void RenderSpread()
    {
        if (_spread is not { } s) return;
        for (int i = 0; i < s.Dials.Count; i++)
        {
            var item = i < s.Room ? s.Items.ElementAtOrDefault(s.First + i) : null;
            bool chosen = item != null && item.Id == s.Chosen;
            s.Cover.Show(s.Dials[i], i == s.Room ? SeriesArt.BackDial(s.Last > 0 ? s.Kind == "apps" ? "Turn: more" : "Turn: more series" : "")
                : item == null ? SeriesArt.EmptyDial : item.Art(chosen ? s.Say : null, chosen));
        }
    }
}
